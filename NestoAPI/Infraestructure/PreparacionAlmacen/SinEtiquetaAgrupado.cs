using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PreparacionAlmacen
{
    // Novedad 1797 (Carlos 28/12/26): lo que llega sin etiqueta (o con un código que no se lee) a una reposición se avisa UNA vez, al terminar
    // de recibirla, y no producto a producto. Cada «Sin etiqueta» se apunta en Modificaciones (sin tabla nueva) y al terminar se leen todos.
    // Si la recepción no se termina, no se avisa. Interruptor en ParametrosUsuario «(defecto)».

    /// <summary>Un «Sin etiqueta» apuntado, a la espera de que se termine la recepción.</summary>
    public class ApunteSinEtiqueta
    {
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public int Unidades { get; set; }
        /// <summary>NoLleva | NoSeLee | Otro.</summary>
        public string Motivo { get; set; }
        public string Comentario { get; set; }
        /// <summary>
        /// El código del envase, si el producto tiene: entonces es cosa de Compras y no del origen (Ariadna#92). Null: de los dos.
        /// </summary>
        public string CodigoEnvase { get; set; }
        public string Origen { get; set; }
        public string NombreOrigen { get; set; }
        /// <summary>Quien preparó la reposición.</summary>
        public string Preparador { get; set; }
        /// <summary>Quien la recibe.</summary>
        public string Usuario { get; set; }
        /// <summary>El de lo leído en curso, para no contar lo de una lectura que luego se descartó. Null: no se sabe.</summary>
        public Guid? IdRecepcion { get; set; }
    }

    /// <summary>Un aviso ya redactado.</summary>
    public class AvisoSinEtiqueta
    {
        public string Titulo { get; set; }
        public List<string> Lineas { get; set; } = new List<string>();
    }

    public static class ReglaAvisoSinEtiquetaAgrupado
    {
        /// <summary>ParametrosUsuario «(defecto)»: sin fila = encendido; «0» = un aviso por producto al momento, como antes.</summary>
        public const string PARAMETRO = "Reposiciones.AvisoSinEtiquetaAgrupado";
        public const int MAXIMO_LINEAS = 25;

        /// <summary>El aviso con esos apuntes, o null si no hay ninguno. <paramref name="paraCompras"/>: qué se le pide a quien lo lee.</summary>
        public static AvisoSinEtiqueta Redactar(int traspaso, string origen, string destino, IEnumerable<ApunteSinEtiqueta> apuntes, bool paraCompras)
        {
            List<ApunteSinEtiqueta> lista = (apuntes ?? Enumerable.Empty<ApunteSinEtiqueta>()).ToList();
            if (lista.Count == 0)
            {
                return null;
            }
            int productos = lista.Select(a => a.Producto).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var aviso = new AvisoSinEtiqueta
            {
                Titulo = $"Reposición {traspaso} ({(string.IsNullOrWhiteSpace(origen) ? "¿?" : origen.Trim())} → {destino?.Trim()}): " +
                    (productos == 1 ? "1 producto llegó" : $"{productos} productos llegaron") + " sin etiqueta o con un código que no se lee"
            };
            List<string> lineas = lista
                .GroupBy(a => new { Producto = a.Producto?.Trim().ToUpperInvariant(), Caso = Caso(a) })
                .Select(g => $"• {g.First().Producto} {g.First().Descripcion}".TrimEnd() + $" ({g.Sum(a => a.Unidades)} ud.): {g.Key.Caso}.")
                .ToList();
            aviso.Lineas.AddRange(lineas.Take(MAXIMO_LINEAS));
            if (lineas.Count > MAXIMO_LINEAS)
            {
                aviso.Lineas.Add($"… y {lineas.Count - MAXIMO_LINEAS} más");
            }
            if (!paraCompras)
            {
                aviso.Lineas.Add("El almacén de origen tiene que etiquetar lo que no lleve código de barras antes de enviarlo (etiqueta EAN-13 desde la reposición).");
            }
            else
            {
                if (lista.Any(a => a.CodigoEnvase != null || a.Motivo == ServicioSinEtiquetaRecepcion.MOTIVO_NO_SE_LEE))
                {
                    aviso.Lineas.Add("Compras: compruebe el código de los que no se leen y, si es otro, dele de alta o cambie el de la ficha.");
                }
                if (lista.Any(a => a.CodigoEnvase == null && a.Motivo != ServicioSinEtiquetaRecepcion.MOTIVO_NO_SE_LEE))
                {
                    aviso.Lineas.Add("Compras: a los que no tienen código de barras se les da uno interno al imprimir su etiqueta (empieza por 29).");
                }
            }
            List<string> quienes = lista.Select(a => UsuarioAuditoriaHelper.SinDominio(a.Usuario)).Where(u => !string.IsNullOrWhiteSpace(u))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (quienes.Count > 0)
            {
                aviso.Lineas.Add($"Lo ha recibido {string.Join(", ", quienes)}.");
            }
            return aviso;
        }

        private static string Caso(ApunteSinEtiqueta a)
        {
            if (a.CodigoEnvase == null)
            {
                return ServicioSinEtiquetaRecepcion.TextoMotivo(a.Motivo, a.Comentario);
            }
            string caso = a.Motivo == ServicioSinEtiquetaRecepcion.MOTIVO_NO_SE_LEE ? "el código no se lee"
                : ServicioSinEtiquetaRecepcion.TextoMotivo(a.Motivo, a.Comentario);
            return $"{caso} (el de la ficha es {a.CodigoEnvase})";
        }
    }

    /// <summary>Los «Sin etiqueta» de cada reposición, hasta que se termina de recibir.</summary>
    public interface IRepositorioSinEtiquetaPorAvisar
    {
        /// <summary>El interruptor <see cref="ReglaAvisoSinEtiquetaAgrupado.PARAMETRO"/>.</summary>
        bool Agrupado();
        Task Apuntar(string empresa, string almacen, int traspaso, ApunteSinEtiqueta apunte);
        /// <summary>Todos los de la reposición (también los de lo recibido en parte), sin los de las lecturas que se descartaron.</summary>
        Task<List<ApunteSinEtiqueta>> Leer(string empresa, string almacen, int traspaso);
    }

    /// <summary>En Modificaciones: Tabla «SinEtiquetaPorAvisar», Anterior = empresa|ALMACÉN|REPO|traspaso, Nuevo = el apunte en JSON.</summary>
    public class RepositorioSinEtiquetaPorAvisarSql : IRepositorioSinEtiquetaPorAvisar
    {
        internal const string TABLA_MODIFICACIONES = "SinEtiquetaPorAvisar";
        /// <summary>Hasta cuántos días atrás se busca: una reposición se recibe mucho antes.</summary>
        internal const int DIAS = 90;

        internal Func<NVEntities> CrearContexto { get; set; } = () => new NVEntities();

        internal static string Clave(string empresa, string almacen, int traspaso)
            => string.Join("|", empresa?.Trim(), almacen?.Trim().ToUpperInvariant(), OrigenRecepcionReposiciones.TIPO, traspaso.ToString(CultureInfo.InvariantCulture));

        public bool Agrupado()
        {
            try
            {
                return ReglaCierreAutomaticoRepartoPropio.Encendido(new LectorParametrosUsuario().LeerParametroSinDefecto(
                    Constantes.Empresas.EMPRESA_POR_DEFECTO, Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, ReglaAvisoSinEtiquetaAgrupado.PARAMETRO));
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Sin etiqueta 1797] No se ha podido leer {ReglaAvisoSinEtiquetaAgrupado.PARAMETRO}: {ex.Message}", ex));
                return true;
            }
        }

        public async Task Apuntar(string empresa, string almacen, int traspaso, ApunteSinEtiqueta apunte)
        {
            using (NVEntities db = CrearContexto())
            {
                _ = await db.Database.ExecuteSqlCommandAsync("INSERT INTO dbo.Modificaciones (Tabla, Anterior, Nuevo) VALUES (@tabla, @clave, @apunte)",
                    new SqlParameter("@tabla", TABLA_MODIFICACIONES), new SqlParameter("@clave", Clave(empresa, almacen, traspaso)),
                    new SqlParameter("@apunte", JsonConvert.SerializeObject(apunte))).ConfigureAwait(false);
            }
        }

        public async Task<List<ApunteSinEtiqueta>> Leer(string empresa, string almacen, int traspaso)
        {
            using (NVEntities db = CrearContexto())
            {
                List<string> filas = await db.Database.SqlQuery<string>(
                    "SELECT Nuevo FROM dbo.Modificaciones WITH (NOLOCK) WHERE Fecha >= @desde AND Tabla = @tabla AND Anterior = @clave ORDER BY Fecha",
                    new SqlParameter("@desde", DateTime.Today.AddDays(-DIAS)), new SqlParameter("@tabla", TABLA_MODIFICACIONES),
                    new SqlParameter("@clave", Clave(empresa, almacen, traspaso))).ToListAsync().ConfigureAwait(false);
                List<ApunteSinEtiqueta> apuntes = filas.Select(JsonConvert.DeserializeObject<ApunteSinEtiqueta>).Where(a => a != null).ToList();
                if (!apuntes.Any(a => a.IdRecepcion.HasValue))
                {
                    return apuntes;
                }
                List<Guid> descartadas = await LecturasRecepcionEnCursoSql.LeerDescartadas(db, new ClaveRecepcionEnCurso
                {
                    Empresa = empresa?.Trim(),
                    Tipo = OrigenRecepcionReposiciones.TIPO,
                    Documento = traspaso.ToString(CultureInfo.InvariantCulture),
                    Almacen = almacen?.Trim().ToUpperInvariant()
                }).ConfigureAwait(false);
                return apuntes.Where(a => !a.IdRecepcion.HasValue || !descartadas.Contains(a.IdRecepcion.Value)).ToList();
            }
        }
    }

    /// <summary>El aviso único, al terminar de recibir la reposición. Nunca lanza: la entrada ya está hecha.</summary>
    public class AvisosSinEtiquetaAlTerminar
    {
        private readonly IRepositorioSinEtiquetaPorAvisar repositorio;
        private readonly IAvisadorSinEtiqueta avisador;
        private readonly Action<Exception> registrar;

        public AvisosSinEtiquetaAlTerminar(IRepositorioSinEtiquetaPorAvisar repositorio, IAvisadorSinEtiqueta avisador, Action<Exception> registrar = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.avisador = avisador ?? throw new ArgumentNullException(nameof(avisador));
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex));
        }

        /// <summary>
        /// Lo apuntado se avisa aunque el interruptor se haya apagado después: nadie más lo iba a contar. Al origen y a quien la preparó, lo que
        /// no tiene código (es lo suyo); a Compras, todo.
        /// </summary>
        public async Task Avisar(string empresa, string almacen, int traspaso)
        {
            try
            {
                List<ApunteSinEtiqueta> apuntes = await repositorio.Leer(empresa, almacen, traspaso).ConfigureAwait(false) ?? new List<ApunteSinEtiqueta>();
                if (apuntes.Count == 0)
                {
                    return;
                }
                string origen = apuntes.Select(a => a.Origen).FirstOrDefault(o => !string.IsNullOrWhiteSpace(o));
                string preparador = apuntes.Select(a => a.Preparador).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
                await avisador.AvisarAlTerminar(empresa, origen, preparador,
                    ReglaAvisoSinEtiquetaAgrupado.Redactar(traspaso, origen, almacen, apuntes.Where(a => a.CodigoEnvase == null), false),
                    ReglaAvisoSinEtiquetaAgrupado.Redactar(traspaso, origen, almacen, apuntes, true)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Sin etiqueta 1797] La reposición {traspaso} está recibida, pero no se ha podido avisar de lo que llegó sin etiqueta: {ex.Message}", ex));
            }
        }
    }
}
