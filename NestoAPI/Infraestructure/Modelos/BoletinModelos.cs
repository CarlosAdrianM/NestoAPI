using Hangfire;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure.Agencias.RepartoPropio.ModeloTiemposParada;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PedidosCompra.PlazosEntrega.ModeloPlazos;
using NestoAPI.Infraestructure.Rapports;
using NestoAPI.Infraestructure.Remesas.ModeloImpagados;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;

namespace NestoAPI.Infraestructure.Modelos
{
    /// <summary>Una semana de la nota real, para el boletín y GET api/Modelos/Resumen.</summary>
    public class NotaSemanaModeloDTO
    {
        public DateTime Semana { get; set; }
        public string Metrica { get; set; }
        public double? Valor { get; set; }
        public int Casos { get; set; }
    }

    /// <summary>Lo que se dice de un modelo en el boletín de los lunes.</summary>
    public class ResumenModeloDTO
    {
        public string Clave { get; set; }
        public string Nombre { get; set; }
        public DateTime? UltimoEntrenamiento { get; set; }
        /// <summary><see cref="ResultadosEntrenamiento"/>; null si no hay ninguno apuntado.</summary>
        public string Resultado { get; set; }
        public string ResultadoTexto { get; set; }
        public string Motivo { get; set; }
        /// <summary>Desde cuándo se usa el modelo activo.</summary>
        public DateTime? EnUsoDesde { get; set; }
        /// <summary>Con el examen todavía insuficiente, cuánto falta (el motivo del registro).</summary>
        public string FaltaExamen { get; set; }
        /// <summary>«Promovido», «SeQueda», «SinDatos» o «Error»: lo que cuenta en la línea de arriba.</summary>
        public string Categoria { get; set; }
        public List<NotaSemanaModeloDTO> Nota { get; set; } = new List<NotaSemanaModeloDTO>();
        /// <summary>«AUC 0,701 · 0,713 · 0,720 · 0,724 (mejora)» o por qué no hay nota.</summary>
        public string Tendencia { get; set; }
        public string Linea { get; set; }
    }

    public class BoletinModelosDTO
    {
        public DateTime Semana { get; set; }
        /// <summary>«Esta semana: 1 promovido, 4 se quedan como estaban, 2 sin datos suficientes».</summary>
        public string Resumen { get; set; }
        public List<ResumenModeloDTO> Modelos { get; set; } = new List<ResumenModeloDTO>();
        public string Texto { get; set; }
    }

    public class ResultadoEnvioBoletinDTO
    {
        public DateTime Semana { get; set; }
        public bool YaEnviado { get; set; }
        public bool Ensayo { get; set; }
        public List<string> Avisados { get; set; } = new List<string>();
        public List<string> Correos { get; set; } = new List<string>();
        public string Mensaje { get; set; }
        public BoletinModelosDTO Boletin { get; set; }
    }

    /// <summary>De los registros de los modelos que ya tenían el suyo (impagados, plazos y tiempos de parada) a la fila común.</summary>
    public static class EntrenamientosPropios
    {
        /// <summary>Con modelo activo = Promovido; sin métrica = DatosInsuficientes; si no, NoPromovido.</summary>
        internal static string Resultado(bool activo, double? metrica)
            => activo ? ResultadosEntrenamiento.PROMOVIDO : (metrica == null ? ResultadosEntrenamiento.DATOS_INSUFICIENTES : ResultadosEntrenamiento.NO_PROMOVIDO);

        public static List<FilaEntrenamientoModelo> DeImpagados(EntrenamientoModeloImpagos ultimo, EntrenamientoModeloImpagos activo)
            => Juntar(ultimo, activo, e => new FilaEntrenamientoModelo
            {
                Id = e.Id, Fecha = e.Fecha, Modelo = ClavesModelos.IMPAGADOS, Origen = e.Origen, Motivo = e.Motivo, ModeloActivo = e.ModeloActivo,
                Resultado = Resultado(e.ModeloActivo, e.AucModelo), EjemplosEntrenamiento = e.EjemplosEntrenamiento, EjemplosExamen = e.EjemplosValidacion,
                PositivosExamen = e.DevueltosValidacion, CorteExamen = e.ValidacionDesde, MetricaPrincipal = "AUC", ValorCandidato = e.AucModelo,
                ValorReferencia = e.AucRegla, Version = e.Version, Segundos = e.Segundos
            });

        public static List<FilaEntrenamientoModelo> DePlazos(EntrenamientoModeloPlazos ultimo, EntrenamientoModeloPlazos activo)
            => Juntar(ultimo, activo, e => new FilaEntrenamientoModelo
            {
                Id = e.Id, Fecha = e.Fecha, Modelo = ClavesModelos.PLAZOS, Origen = e.Origen, Motivo = e.Motivo, ModeloActivo = e.ModeloActivo,
                Resultado = Resultado(e.ModeloActivo, e.ErrorMedioModelo), EjemplosEntrenamiento = e.EjemplosEntrenamiento, EjemplosExamen = e.EjemplosValidacion,
                CorteExamen = e.ValidacionDesde, MetricaPrincipal = "Error medio (días)", ValorCandidato = e.ErrorMedioModelo, ValorReferencia = e.ErrorMedioRegla,
                Version = e.Version, Segundos = e.Segundos
            });

        public static List<FilaEntrenamientoModelo> DeTiempos(EntrenamientoModeloTiemposParada ultimo, EntrenamientoModeloTiemposParada activo)
            => Juntar(ultimo, activo, e => new FilaEntrenamientoModelo
            {
                Id = e.Id, Fecha = e.Fecha, Modelo = ClavesModelos.TIEMPOS_PARADA, Origen = e.Origen,
                Motivo = string.IsNullOrWhiteSpace(e.Motivo) ? e.Veredicto : e.Motivo, ModeloActivo = e.ModeloActivo,
                Resultado = Resultado(e.ModeloActivo, e.ErrorMedioModelo), EjemplosEntrenamiento = e.EjemplosEntrenamiento, EjemplosExamen = e.EjemplosValidacion,
                CorteExamen = e.ValidacionDesde, MetricaPrincipal = "Error medio (minutos)", ValorCandidato = e.ErrorMedioModelo, ValorReferencia = e.ErrorMedioRegla,
                Version = e.Version, Segundos = e.Segundos
            });

        private static List<FilaEntrenamientoModelo> Juntar<T>(T ultimo, T activo, Func<T, FilaEntrenamientoModelo> convertir) where T : class
        {
            var filas = new List<FilaEntrenamientoModelo>();
            if (ultimo != null)
            {
                filas.Add(convertir(ultimo));
            }
            if (activo != null && !ReferenceEquals(activo, ultimo))
            {
                FilaEntrenamientoModelo f = convertir(activo);
                if (filas.All(x => x.Id != f.Id))
                {
                    filas.Add(f);
                }
            }
            return filas;
        }
    }

    /// <summary>
    /// Carlos, 14/12/26: el boletín de los modelos de los lunes (función pura). Por cada uno de los siete: el último entrenamiento y su
    /// resultado, el motivo en una frase, desde cuándo se usa el activo, cuánto examen falta si no hay bastante y la tendencia de la nota
    /// real de las últimas 4 semanas, si la hay. Arriba, la línea «Esta semana: …».
    /// </summary>
    public static class ReglaBoletinModelos
    {
        public const string PROMOVIDO = "Promovido";
        public const string SE_QUEDA = "SeQueda";
        public const string SIN_DATOS = "SinDatos";
        public const string ERROR = "Error";
        public const int SEMANAS_TENDENCIA = 4;
        internal const int LARGO_MOTIVO = 300;
        private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

        public static BoletinModelosDTO Construir(DateTime hoy, IEnumerable<FilaEntrenamientoModelo> entrenamientos, IEnumerable<FilaNotaSemanal> notas,
            IDictionary<string, DateTime?> enUsoDesdeFicheros = null)
        {
            List<FilaEntrenamientoModelo> filas = (entrenamientos ?? Enumerable.Empty<FilaEntrenamientoModelo>()).Where(f => f != null).ToList();
            List<FilaNotaSemanal> todasNotas = (notas ?? Enumerable.Empty<FilaNotaSemanal>()).Where(n => n != null).ToList();
            var boletin = new BoletinModelosDTO { Semana = ReglaNotaSemanal.Lunes(hoy) };
            foreach (string clave in ClavesModelos.Todos)
            {
                DateTime? desdeFichero = null;
                _ = enUsoDesdeFicheros != null && enUsoDesdeFicheros.TryGetValue(clave, out desdeFichero);
                boletin.Modelos.Add(Modelo(clave, hoy.Date, filas.Where(f => f.Modelo == clave).ToList(), todasNotas.Where(n => n.Modelo == clave).ToList(), desdeFichero));
            }
            boletin.Resumen = LineaResumen(boletin.Modelos);
            var texto = new StringBuilder();
            _ = texto.AppendLine(boletin.Resumen + ".");
            foreach (ResumenModeloDTO m in boletin.Modelos)
            {
                _ = texto.AppendLine("• " + m.Linea);
            }
            boletin.Texto = texto.ToString().TrimEnd();
            return boletin;
        }

        internal static ResumenModeloDTO Modelo(string clave, DateTime hoy, List<FilaEntrenamientoModelo> filas, List<FilaNotaSemanal> notas, DateTime? enUsoDesdeFichero)
        {
            FilaEntrenamientoModelo ultimo = filas.OrderByDescending(f => f.Fecha).ThenByDescending(f => f.Id).FirstOrDefault();
            FilaEntrenamientoModelo activo = filas.Where(f => f.ModeloActivo).OrderByDescending(f => f.Fecha).ThenByDescending(f => f.Id).FirstOrDefault();
            bool estaSemana = ultimo != null && ultimo.Fecha >= hoy.AddDays(-7);
            var r = new ResumenModeloDTO
            {
                Clave = clave,
                Nombre = ClavesModelos.Nombre(clave),
                UltimoEntrenamiento = ultimo?.Fecha,
                Resultado = ultimo?.Resultado,
                ResultadoTexto = TextoResultado(ultimo?.Resultado),
                Motivo = UnaFrase(ultimo?.Motivo),
                EnUsoDesde = activo?.Fecha ?? enUsoDesdeFichero,
                FaltaExamen = ultimo?.Resultado == ResultadosEntrenamiento.SIN_EXAMEN ? UnaFrase(ultimo.Motivo) : null
            };
            if (ultimo == null)
            {
                r.Categoria = SIN_DATOS;
            }
            else if (!estaSemana)
            {
                r.Categoria = SE_QUEDA;
            }
            else
            {
                switch (ultimo.Resultado)
                {
                    case ResultadosEntrenamiento.PROMOVIDO: r.Categoria = PROMOVIDO; break;
                    case ResultadosEntrenamiento.ERROR: r.Categoria = ERROR; break;
                    case ResultadosEntrenamiento.SIN_EXAMEN:
                    case ResultadosEntrenamiento.DATOS_INSUFICIENTES: r.Categoria = SIN_DATOS; break;
                    default: r.Categoria = SE_QUEDA; break;
                }
            }

            FuenteNotaModelo fuente = CatalogoNotaModelos.De(clave);
            if (fuente != null)
            {
                string principal = fuente.Metricas[0];
                r.Nota = notas.Where(n => n.Metrica == principal).OrderByDescending(n => n.Semana).Take(SEMANAS_TENDENCIA).OrderBy(n => n.Semana)
                    .Select(n => new NotaSemanaModeloDTO { Semana = n.Semana, Metrica = n.Metrica, Valor = n.Valor, Casos = n.Casos }).ToList();
                r.Tendencia = Tendencia(principal, r.Nota);
            }
            else
            {
                r.Tendencia = CatalogoNotaModelos.SinNota.TryGetValue(clave, out string porQue) ? porQue : "no tiene nota real";
            }
            r.Linea = Linea(r, estaSemana);
            return r;
        }

        /// <summary>«AUC 0,701 · 0,713 · 0,720 · 0,724 (mejora)».</summary>
        internal static string Tendencia(string metrica, List<NotaSemanaModeloDTO> nota)
        {
            List<NotaSemanaModeloDTO> conValor = nota.Where(n => n.Valor.HasValue).ToList();
            if (conValor.Count == 0)
            {
                return "nota real: todavía no hay ninguna semana cerrada con resultado";
            }
            string serie = string.Join(" · ", conValor.Select(n => MetricasNota.Formatear(metrica, n.Valor)));
            string texto = $"nota real ({MetricasNota.Nombre(metrica)}, {(conValor.Count == 1 ? "1 semana" : conValor.Count + " semanas")}): {serie}";
            if (conValor.Count < 2)
            {
                return texto;
            }
            double delta = conValor[conValor.Count - 1].Valor.Value - conValor[0].Valor.Value;
            double umbral = metrica == MetricasNota.ERROR_MEDIO_DIAS ? 0.5 : 0.01;
            string sentido = Math.Abs(delta) < umbral
                ? "estable"
                : ((delta > 0) == MetricasNota.MayorEsMejor(metrica) ? "mejora" : "empeora");
            return $"{texto} ({sentido})";
        }

        internal static string LineaResumen(List<ResumenModeloDTO> modelos)
        {
            int promovidos = modelos.Count(m => m.Categoria == PROMOVIDO);
            int seQuedan = modelos.Count(m => m.Categoria == SE_QUEDA);
            int sinDatos = modelos.Count(m => m.Categoria == SIN_DATOS);
            int errores = modelos.Count(m => m.Categoria == ERROR);
            var partes = new List<string>
            {
                promovidos == 1 ? "1 promovido" : $"{promovidos} promovidos",
                seQuedan == 1 ? "1 se queda como estaba" : $"{seQuedan} se quedan como estaban",
                $"{sinDatos} sin datos suficientes"
            };
            if (errores > 0)
            {
                partes.Add(errores == 1 ? "1 con error" : $"{errores} con error");
            }
            return "Esta semana: " + string.Join(", ", partes);
        }

        internal static string TextoResultado(string resultado)
        {
            switch (resultado)
            {
                case null: return "sin entrenamientos apuntados";
                case ResultadosEntrenamiento.PROMOVIDO: return "promovido";
                case ResultadosEntrenamiento.NO_PROMOVIDO: return "se queda el que estaba";
                case ResultadosEntrenamiento.SIN_EXAMEN: return "se queda el que estaba (todavía no hay examen suficiente)";
                case ResultadosEntrenamiento.DATOS_INSUFICIENTES: return "sin datos suficientes";
                case ResultadosEntrenamiento.ERROR: return "error";
                default: return resultado;
            }
        }

        private static string Linea(ResumenModeloDTO r, bool estaSemana)
        {
            var sb = new StringBuilder(r.Nombre + ": ");
            if (r.UltimoEntrenamiento == null)
            {
                _ = sb.Append("sin entrenamientos apuntados (¿falta lanzar el script o todavía no ha entrenado?).");
            }
            else
            {
                _ = sb.Append(estaSemana ? "esta semana, " : "sin entrenar esta semana; el último, ");
                _ = sb.Append($"el {r.UltimoEntrenamiento.Value.ToString("dd/MM/yyyy", Es)}: {r.ResultadoTexto}.");
                if (!string.IsNullOrWhiteSpace(r.Motivo) && r.Resultado != ResultadosEntrenamiento.SIN_EXAMEN)
                {
                    _ = sb.Append($" {Mayuscula(r.Motivo)}.");
                }
                if (r.FaltaExamen != null)
                {
                    _ = sb.Append($" {Mayuscula(r.FaltaExamen)}.");
                }
            }
            _ = sb.Append(r.EnUsoDesde.HasValue ? $" En uso desde el {r.EnUsoDesde.Value.ToString("dd/MM/yyyy", Es)}." : " Sin modelo en uso.");
            if (!string.IsNullOrWhiteSpace(r.Tendencia))
            {
                _ = sb.Append($" {Mayuscula(r.Tendencia)}.");
            }
            return sb.ToString().Replace("..", ".");
        }

        /// <summary>El motivo en una frase: sin el punto final y, si es muy largo, cortado.</summary>
        internal static string UnaFrase(string motivo)
        {
            if (string.IsNullOrWhiteSpace(motivo))
            {
                return null;
            }
            string limpio = motivo.Replace("\r", " ").Replace("\n", " ").Trim().TrimEnd('.');
            return limpio.Length <= LARGO_MOTIVO ? limpio : limpio.Substring(0, LARGO_MOTIVO - 1).TrimEnd() + "…";
        }

        private static string Mayuscula(string texto) => string.IsNullOrEmpty(texto) ? texto : char.ToUpper(texto[0], Es) + texto.Substring(1);

        /// <summary>El correo: el mismo contenido, en HTML sencillo.</summary>
        public static string Html(BoletinModelosDTO b)
        {
            var sb = new StringBuilder();
            _ = sb.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;font-size:14px;color:#222\">");
            _ = sb.Append($"<p><strong>{WebUtility.HtmlEncode(b.Resumen)}.</strong></p><ul>");
            foreach (ResumenModeloDTO m in b.Modelos)
            {
                _ = sb.Append($"<li style=\"margin-bottom:8px\">{WebUtility.HtmlEncode(m.Linea)}</li>");
            }
            _ = sb.Append("</ul><p style=\"color:#666;font-size:12px\">Boletín semanal de los modelos (NestoAPI, job «modelos-boletin»). " +
                "El detalle, en GET api/Modelos/Resumen.</p></div>");
            return sb.ToString();
        }
    }

    /// <summary>Que el boletín de una semana salga una sola vez (dbo.Modificaciones, como los demás correos semanales).</summary>
    public interface IRegistroBoletinModelos
    {
        DateTime? EnviadoEl(DateTime lunes);
        void Apuntar(DateTime lunes, string resumen, string usuario);
    }

    public class RegistroBoletinModelosSql : IRegistroBoletinModelos
    {
        public const string TABLA = "ModelosBoletin";

        internal const string SQL_ENVIADO = @"
SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
SELECT TOP 1 m.Fecha FROM Modificaciones m WITH (NOLOCK)
WHERE m.Tabla = @Tabla AND m.Fecha >= @Desde AND m.Anterior = @Clave
ORDER BY m.Fecha;";

        internal const string SQL_APUNTAR = "INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo, Usuario) VALUES (@Tabla, @Clave, @Nuevo, @Usuario);";

        private readonly string cadenaConexion;

        public RegistroBoletinModelosSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion;
        }

        public static RegistroBoletinModelosSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"]
                ?? throw new ConfigurationErrorsException("Falta la cadena de conexión NestoConnection");
            return new RegistroBoletinModelosSql(new SqlConnectionStringBuilder(origen.ConnectionString) { ApplicationName = "NestoAPI (boletín de modelos)" }.ConnectionString);
        }

        /// <summary>«Semana 2026-12-14»: lo que va en Modificaciones.Anterior (el lunes del boletín).</summary>
        public static string Clave(DateTime lunes) => "Semana " + ReglaNotaSemanal.Lunes(lunes).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public DateTime? EnviadoEl(DateTime lunes)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_ENVIADO, conexion) { CommandTimeout = 30 })
            {
                _ = comando.Parameters.Add("@Tabla", SqlDbType.NVarChar, 50).Value = TABLA;
                _ = comando.Parameters.Add("@Desde", SqlDbType.DateTime).Value = ReglaNotaSemanal.Lunes(lunes);
                _ = comando.Parameters.Add("@Clave", SqlDbType.NVarChar, 100).Value = Clave(lunes);
                conexion.Open();
                object fecha = comando.ExecuteScalar();
                return fecha == null || fecha == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(fecha);
            }
        }

        public void Apuntar(DateTime lunes, string resumen, string usuario)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_APUNTAR, conexion) { CommandTimeout = 30 })
            {
                string u = string.IsNullOrWhiteSpace(usuario) ? BoletinModelosJobsService.USUARIO : usuario.Trim();
                _ = comando.Parameters.Add("@Tabla", SqlDbType.NVarChar, 50).Value = TABLA;
                _ = comando.Parameters.Add("@Clave", SqlDbType.NVarChar, 100).Value = Clave(lunes);
                _ = comando.Parameters.Add("@Nuevo", SqlDbType.NVarChar, -1).Value = Newtonsoft.Json.JsonConvert.SerializeObject(new { Resumen = resumen });
                _ = comando.Parameters.Add("@Usuario", SqlDbType.NVarChar, 50).Value = u.Length > 50 ? u.Substring(0, 50) : u;
                conexion.Open();
                _ = comando.ExecuteNonQuery();
            }
        }
    }

    /// <summary>
    /// Carlos, 14/12/26: arma el boletín (lecturas sustituibles en los tests), lo manda una vez por semana o en ensayo solo a quien lo pide.
    /// Nunca lanza por un modelo: si una lectura falla, ese modelo sale sin datos y el error va a ELMAH.
    /// </summary>
    public interface IServicioBoletinModelos
    {
        BoletinModelosDTO Resumen();
        ResultadoEnvioBoletinDTO Ensayo(string usuario, string correoEnsayo);
    }

    public class ServicioBoletinModelos : IServicioBoletinModelos
    {
        public const string PARAMETRO_CORREO = "Modelos.BoletinCorreo";
        public const string TITULO = "Boletín de los modelos";
        public const string REMITENTE = "nesto@nuevavision.es";
        public const string NOMBRE_REMITENTE = "Nesto - Nueva Visión";
        internal const string DOMINIO_ENSAYO = "@nuevavision.es";

        private readonly IReadOnlyList<Func<List<FilaEntrenamientoModelo>>> fuentesEntrenamientos;
        private readonly Func<DateTime, List<FilaNotaSemanal>> leerNotas;
        private readonly Func<IDictionary<string, DateTime?>> leerEnUsoDesde;
        private readonly IRegistroBoletinModelos registro;
        private readonly IServicioNotificacionesPush notificaciones;
        private readonly IServicioCorreoElectronico correo;
        private readonly Func<string> leerCorreos;
        private readonly Func<string, string> leerAppSetting;
        private readonly Func<DateTime> ahora;
        private readonly Action<Exception> registrarError;

        public ServicioBoletinModelos() : this(null)
        {
        }

        internal ServicioBoletinModelos(IReadOnlyList<Func<List<FilaEntrenamientoModelo>>> fuentesEntrenamientos, Func<DateTime, List<FilaNotaSemanal>> leerNotas = null,
            Func<IDictionary<string, DateTime?>> leerEnUsoDesde = null, IRegistroBoletinModelos registro = null, IServicioNotificacionesPush notificaciones = null,
            IServicioCorreoElectronico correo = null, Func<string> leerCorreos = null, Func<string, string> leerAppSetting = null, Func<DateTime> ahora = null,
            Action<Exception> registrarError = null)
        {
            this.fuentesEntrenamientos = fuentesEntrenamientos ?? FuentesProduccion();
            this.leerNotas = leerNotas ?? (desde => AlmacenNotaSemanalSql.DesdeConfiguracion().LeerDesde(desde));
            this.leerEnUsoDesde = leerEnUsoDesde ?? EnUsoDesdeFicheros;
            this.registro = registro ?? RegistroBoletinModelosSql.DesdeConfiguracion();
            this.notificaciones = notificaciones ?? new ServicioNotificacionesPush();
            this.correo = correo ?? new ServicioCorreoElectronico();
            this.leerCorreos = leerCorreos ?? (() => new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, PARAMETRO_CORREO));
            this.leerAppSetting = leerAppSetting ?? (clave => ConfigurationManager.AppSettings[clave]);
            this.ahora = ahora ?? (() => DateTime.Now);
            this.registrarError = registrarError ?? (ex => ElmahHelper.Log(ex, BoletinModelosJobsService.USUARIO));
        }

        /// <summary>Registro común + los tres modelos que ya tenían su tabla (cada lectura por separado: si una falla, las demás siguen).</summary>
        internal static List<Func<List<FilaEntrenamientoModelo>>> FuentesProduccion() => new List<Func<List<FilaEntrenamientoModelo>>>
        {
            () => AlmacenEntrenamientosModelosSql.DesdeConfiguracion().LeerUltimas(),
            () =>
            {
                RepositorioModeloImpagos r = RepositorioModeloImpagos.DesdeConfiguracion();
                return EntrenamientosPropios.DeImpagados(r.UltimoEntrenamiento(), r.UltimoActivo());
            },
            () =>
            {
                RepositorioModeloPlazos r = RepositorioModeloPlazos.DesdeConfiguracion();
                return EntrenamientosPropios.DePlazos(r.UltimoEntrenamiento(), r.UltimoActivo());
            },
            () =>
            {
                RepositorioModeloTiemposParada r = RepositorioModeloTiemposParada.DesdeConfiguracion();
                return EntrenamientosPropios.DeTiempos(r.Ultimos(1).FirstOrDefault(), r.UltimoActivo());
            }
        };

        /// <summary>Los de llamadas guardan en su carpeta desde cuándo está el activo (por si el registro todavía no tiene su fila activa).</summary>
        private static IDictionary<string, DateTime?> EnUsoDesdeFicheros()
        {
            var fechas = new Dictionary<string, DateTime?>();
            fechas[ClavesModelos.LLAMADAS] = AlmacenModeloLlamadas.Produccion().FechaModeloActivo();
            AlmacenModeloLlamadas subgrupo = AlmacenModeloLlamadas.ProduccionSubgrupo();
            fechas[ClavesModelos.LLAMADAS_SUBGRUPO] = subgrupo.RutaModeloActivo == null ? null : subgrupo.FechaModeloActivo();
            return fechas;
        }

        public BoletinModelosDTO Resumen()
        {
            DateTime hoy = ahora().Date;
            var entrenamientos = new List<FilaEntrenamientoModelo>();
            foreach (Func<List<FilaEntrenamientoModelo>> fuente in fuentesEntrenamientos)
            {
                try
                {
                    entrenamientos.AddRange(fuente() ?? new List<FilaEntrenamientoModelo>());
                }
                catch (Exception ex)
                {
                    registrarError(new Exception($"[Boletín de los modelos] No se han podido leer unos entrenamientos: {ex.Message}", ex));
                }
            }
            List<FilaNotaSemanal> notas = new List<FilaNotaSemanal>();
            try
            {
                notas = leerNotas(ReglaNotaSemanal.Lunes(hoy).AddDays(-7 * (ReglaBoletinModelos.SEMANAS_TENDENCIA + 8))) ?? notas;
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Boletín de los modelos] No se ha podido leer la nota semanal: {ex.Message}", ex));
            }
            IDictionary<string, DateTime?> enUso = null;
            try
            {
                enUso = leerEnUsoDesde();
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Boletín de los modelos] No se ha podido leer la fecha de los modelos de llamadas: {ex.Message}", ex));
            }
            return ReglaBoletinModelos.Construir(hoy, entrenamientos, notas, enUso);
        }

        /// <summary>El del job: una vez por semana (si ya salió, no hace nada).</summary>
        public ResultadoEnvioBoletinDTO EnviarSemanal()
        {
            DateTime lunes = ReglaNotaSemanal.Lunes(ahora());
            var r = new ResultadoEnvioBoletinDTO { Semana = lunes };
            if (registro.EnviadoEl(lunes) != null)
            {
                r.YaEnviado = true;
                r.Mensaje = "El boletín de esta semana ya se envió.";
                return r;
            }
            r.Boletin = Resumen();
            foreach (string usuario in ReentrenamientoModeloLlamadasJobsService.Destinatarios(leerAppSetting))
            {
                if (Avisar(usuario, r.Boletin))
                {
                    r.Avisados.Add(usuario);
                }
            }
            foreach (string direccion in Direcciones(LeerCorreos()))
            {
                if (Enviar(direccion, r.Boletin))
                {
                    r.Correos.Add(direccion);
                }
            }
            registro.Apuntar(lunes, r.Boletin.Resumen, BoletinModelosJobsService.USUARIO);
            r.Mensaje = $"Boletín enviado: {r.Avisados.Count} avisos y {r.Correos.Count} correos.";
            return r;
        }

        /// <summary>POST api/Modelos/Boletin/Ensayo: solo a quien lo pide (campana y, si da un correo @nuevavision.es, ese correo). No cuenta como enviado.</summary>
        public ResultadoEnvioBoletinDTO Ensayo(string usuario, string correoEnsayo)
        {
            var r = new ResultadoEnvioBoletinDTO { Semana = ReglaNotaSemanal.Lunes(ahora()), Ensayo = true, Boletin = Resumen() };
            if (!string.IsNullOrWhiteSpace(usuario) && Avisar(usuario, r.Boletin))
            {
                r.Avisados.Add(usuario);
            }
            string direccion = DireccionEnsayo(correoEnsayo);
            if (direccion != null && Enviar(direccion, r.Boletin))
            {
                r.Correos.Add(direccion);
            }
            r.Mensaje = "Ensayo: solo a usted; no cuenta como el boletín de la semana.";
            return r;
        }

        /// <summary>Solo direcciones de la casa para el ensayo; null si no vale.</summary>
        internal static string DireccionEnsayo(string valor)
        {
            List<string> d = Direcciones(valor);
            return d.Count == 1 && d[0].EndsWith(DOMINIO_ENSAYO, StringComparison.OrdinalIgnoreCase) ? d[0] : null;
        }

        /// <summary>Las direcciones válidas de Modelos.BoletinCorreo (separadas por «;» o «,»).</summary>
        internal static List<string> Direcciones(string valor)
        {
            var direcciones = new List<string>();
            if (string.IsNullOrWhiteSpace(valor))
            {
                return direcciones;
            }
            foreach (string parte in valor.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string limpia = parte.Trim();
                try
                {
                    var direccion = new MailAddress(limpia);
                    if (direccion.Address == limpia && !direcciones.Contains(limpia, StringComparer.OrdinalIgnoreCase))
                    {
                        direcciones.Add(limpia);
                    }
                }
                catch (FormatException)
                {
                }
            }
            return direcciones;
        }

        private string LeerCorreos()
        {
            try
            {
                return leerCorreos();
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Boletín de los modelos] No se ha podido leer {PARAMETRO_CORREO}: {ex.Message}", ex));
                return null;
            }
        }

        private bool Avisar(string usuario, BoletinModelosDTO boletin)
        {
            try
            {
                notificaciones.GuardarEnBuzonDeUsuario(usuario, Constantes.Aplicaciones.NESTO, new NotificacionPushDTO
                {
                    Titulo = TITULO,
                    Cuerpo = boletin.Texto,
                    Tipo = NotificacionesController.TIPO_AVISO_NESTO,
                    Datos = new Dictionary<string, string> { ["tipo"] = NotificacionesController.TIPO_AVISO_NESTO }
                });
                return true;
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Boletín de los modelos] No se pudo avisar a {usuario}: {ex.Message}", ex));
                return false;
            }
        }

        private bool Enviar(string direccion, BoletinModelosDTO boletin)
        {
            try
            {
                using (var mail = new MailMessage())
                {
                    mail.From = new MailAddress(REMITENTE, NOMBRE_REMITENTE);
                    mail.To.Add(new MailAddress(direccion));
                    mail.Subject = $"{TITULO}: {boletin.Resumen}";
                    mail.Body = ReglaBoletinModelos.Html(boletin);
                    mail.IsBodyHtml = true;
                    return correo.EnviarCorreoSMTP(mail);
                }
            }
            catch (Exception ex)
            {
                registrarError(new Exception($"[Boletín de los modelos] No se pudo enviar a {direccion}: {ex.Message}", ex));
                return false;
            }
        }
    }

    /// <summary>Carlos, 14/12/26: job «modelos-boletin», los lunes a las 8:35 (hora de Madrid). Una vez por semana.</summary>
    public static class BoletinModelosJobsService
    {
        public const string ID_JOB = "modelos-boletin";
        public const string CRON = "35 8 * * 1";
        public const string USUARIO = "Sistema (boletín de modelos)";

        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        public static void Ejecutar()
        {
            _ = new ServicioBoletinModelos().EnviarSemanal();
        }
    }
}
