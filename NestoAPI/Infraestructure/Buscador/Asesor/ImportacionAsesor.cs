using NestoAPI.Models;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    public class FichaImportacionAsesor
    {
        public string Producto { get; set; }
        public string Texto { get; set; }
        public JToken Resumen { get; set; }
        public JToken Venta { get; set; }
    }

    public class CriterioImportacionAsesor
    {
        public string Clave { get; set; }
        public string Origen { get; set; }
        public JToken Datos { get; set; }
    }

    /// <summary>
    /// POST api/Buscador/Asesor/Importar. Se puede importar por partes (solo fichas, solo criterios, solo textos, o las fichas en varios
    /// trozos): lo que no viene no se toca, salvo con <see cref="DesactivarLasQueNoVengan"/>, que desactiva las fichas o criterios activos
    /// que no vengan (solo del tipo que venga).
    /// </summary>
    public class PeticionImportacionAsesor
    {
        public bool Ensayo { get; set; } = true;
        public List<FichaImportacionAsesor> Fichas { get; set; }
        public List<CriterioImportacionAsesor> Criterios { get; set; }
        public Dictionary<string, string> Textos { get; set; }
        public bool DesactivarLasQueNoVengan { get; set; }
    }

    public class RecuentoImportacionAsesorDTO
    {
        public int Nuevas { get; set; }
        public int Cambiadas { get; set; }
        public int Iguales { get; set; }
        public int Desactivadas { get; set; }
    }

    public class ResultadoImportacionAsesorDTO
    {
        public bool Ensayo { get; set; }
        public RecuentoImportacionAsesorDTO Fichas { get; set; } = new RecuentoImportacionAsesorDTO();
        public RecuentoImportacionAsesorDTO Criterios { get; set; } = new RecuentoImportacionAsesorDTO();
        public RecuentoImportacionAsesorDTO Textos { get; set; } = new RecuentoImportacionAsesorDTO();
        public string Mensaje { get; set; }
    }

    public class FichaExistenteAsesor
    {
        public string Producto { get; set; }
        public string Texto { get; set; }
        public string Resumen { get; set; }
        public string Venta { get; set; }
        public bool Activa { get; set; }
    }

    public class CriterioExistenteAsesor
    {
        public string Clave { get; set; }
        public string Origen { get; set; }
        public string Datos { get; set; }
        public bool Activo { get; set; }
    }

    public class TextoExistenteAsesor
    {
        public string Clave { get; set; }
        public int UltimaVersion { get; set; }
        /// <summary>El texto vigente (null si no hay ninguno vigente).</summary>
        public string Vigente { get; set; }
    }

    public class ExistentesImportacionAsesor
    {
        public List<FichaExistenteAsesor> Fichas { get; set; } = new List<FichaExistenteAsesor>();
        public List<CriterioExistenteAsesor> Criterios { get; set; } = new List<CriterioExistenteAsesor>();
        public List<TextoExistenteAsesor> Textos { get; set; } = new List<TextoExistenteAsesor>();
    }

    public class PlanImportacionAsesor
    {
        public List<FichaImportacionAsesor> FichasNuevas { get; set; } = new List<FichaImportacionAsesor>();
        public List<FichaImportacionAsesor> FichasCambiadas { get; set; } = new List<FichaImportacionAsesor>();
        public List<string> FichasDesactivar { get; set; } = new List<string>();
        public List<CriterioImportacionAsesor> CriteriosNuevos { get; set; } = new List<CriterioImportacionAsesor>();
        public List<CriterioImportacionAsesor> CriteriosCambiados { get; set; } = new List<CriterioImportacionAsesor>();
        public List<string> CriteriosDesactivar { get; set; } = new List<string>();
        /// <summary>Clave → (versión nueva, texto).</summary>
        public List<TextoVigenteAsesor> TextosNuevos { get; set; } = new List<TextoVigenteAsesor>();
        public ResultadoImportacionAsesorDTO Resultado { get; set; } = new ResultadoImportacionAsesorDTO();

        public bool HayCambios => FichasNuevas.Count + FichasCambiadas.Count + FichasDesactivar.Count + CriteriosNuevos.Count
            + CriteriosCambiados.Count + CriteriosDesactivar.Count + TextosNuevos.Count > 0;
    }

    /// <summary>LA REGLA de la importación (pura): valida y compara con lo que hay. Un texto que cambia crea una versión, no pisa la anterior.</summary>
    public static class ReglaImportacionAsesor
    {
        public const int LARGO_PRODUCTO = 15;
        public const int LARGO_CLAVE = 100;
        public const int LARGO_ORIGEN = 20;
        private const int MAXIMO_ERRORES = 20;

        /// <summary>Lee el cuerpo SIN convertir fechas (las cadenas que parecen fechas se guardan tal cual).</summary>
        public static PeticionImportacionAsesor Leer(string cuerpo)
        {
            JToken token = TextoPython.Leer(cuerpo);
            if (!(token is JObject))
            {
                throw new JsonSerializationException("El cuerpo tiene que ser un objeto JSON.");
            }
            return token.ToObject<PeticionImportacionAsesor>(JsonSerializer.Create(TextoPython.Lectura));
        }

        public static List<string> Validar(PeticionImportacionAsesor p)
        {
            List<string> errores = new List<string>();
            if (p == null || (p.Fichas == null && p.Criterios == null && p.Textos == null))
            {
                errores.Add("No ha mandado nada que importar (Fichas, Criterios o Textos).");
                return errores;
            }
            if (p.Fichas != null)
            {
                HashSet<string> vistas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < p.Fichas.Count; i++)
                {
                    FichaImportacionAsesor f = p.Fichas[i];
                    string producto = f?.Producto?.Trim();
                    string donde = $"Ficha {i + 1}" + (string.IsNullOrEmpty(producto) ? string.Empty : $" ({producto})");
                    if (f == null || string.IsNullOrEmpty(producto)) errores.Add($"{donde}: falta el producto.");
                    else if (producto.Length > LARGO_PRODUCTO) errores.Add($"{donde}: el producto tiene más de {LARGO_PRODUCTO} caracteres.");
                    else if (!vistas.Add(producto)) errores.Add($"{donde}: el producto está repetido.");
                    if (f != null && string.IsNullOrWhiteSpace(f.Texto)) errores.Add($"{donde}: falta el texto.");
                    if (f != null && !TextoPython.EsNulo(f.Resumen) && f.Resumen.Type != JTokenType.Object) errores.Add($"{donde}: el resumen tiene que ser un objeto JSON.");
                    if (f != null && !TextoPython.EsNulo(f.Venta) && f.Venta.Type != JTokenType.Object) errores.Add($"{donde}: la ficha de venta tiene que ser un objeto JSON.");
                }
            }
            if (p.Criterios != null)
            {
                HashSet<string> vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < p.Criterios.Count; i++)
                {
                    CriterioImportacionAsesor c = p.Criterios[i];
                    string clave = c?.Clave?.Trim();
                    string donde = $"Criterio {i + 1}" + (string.IsNullOrEmpty(clave) ? string.Empty : $" ({clave})");
                    if (c == null || string.IsNullOrEmpty(clave)) errores.Add($"{donde}: falta la clave.");
                    else if (clave.Length > LARGO_CLAVE) errores.Add($"{donde}: la clave tiene más de {LARGO_CLAVE} caracteres.");
                    else if (!vistos.Add(clave)) errores.Add($"{donde}: la clave está repetida.");
                    if (c != null && (string.IsNullOrWhiteSpace(c.Origen) || c.Origen.Trim().Length > LARGO_ORIGEN)) errores.Add($"{donde}: falta el origen o es demasiado largo.");
                    if (c != null && !(c.Datos is JObject)) errores.Add($"{donde}: los datos tienen que ser un objeto JSON.");
                }
            }
            if (p.Textos != null)
            {
                foreach (KeyValuePair<string, string> t in p.Textos)
                {
                    if (!TextosAsesor.IMPORTABLES.Contains((t.Key ?? string.Empty).Trim().ToUpperInvariant()))
                    {
                        errores.Add($"Texto «{t.Key}»: no es ninguno de {string.Join(", ", TextosAsesor.IMPORTABLES)}.");
                    }
                    else if (string.IsNullOrWhiteSpace(t.Value))
                    {
                        errores.Add($"Texto «{t.Key}»: está vacío.");
                    }
                    else if (t.Key.Trim().ToUpperInvariant() == TextosAsesor.DUDA_REPASO && !t.Value.Contains(TextosAsesor.MARCADOR_DUDA_REPASO))
                    {
                        errores.Add($"Texto «{t.Key}»: le falta «{TextosAsesor.MARCADOR_DUDA_REPASO}», donde va lo que se pregunta.");
                    }
                    else if (t.Key.Trim().ToUpperInvariant() == TextosAsesor.MEDICACION && !EsExpresionValida(t.Value))
                    {
                        errores.Add($"Texto «{t.Key}»: no es una expresión regular válida.");
                    }
                    else if (t.Key.Trim().ToUpperInvariant() == TextosAsesor.NOTA_SIN && !t.Value.Contains(TextosAsesor.MARCADOR_NOTA_SIN))
                    {
                        errores.Add($"Texto «{t.Key}»: le falta «{TextosAsesor.MARCADOR_NOTA_SIN}», donde van los ingredientes.");
                    }
                    else if (t.Key.Trim().ToUpperInvariant() == TextosAsesor.FAMILIAS_INGREDIENTES && !SonFamiliasValidas(t.Value, out string motivo))
                    {
                        errores.Add($"Texto «{t.Key}»: {motivo}");
                    }
                }
            }
            if (errores.Count > MAXIMO_ERRORES)
            {
                int resto = errores.Count - MAXIMO_ERRORES;
                errores = errores.Take(MAXIMO_ERRORES).ToList();
                errores.Add($"Y {resto} errores más.");
            }
            return errores;
        }

        private static bool SonFamiliasValidas(string json, out string motivo)
        {
            try
            {
                ReglaFiltrosAsesor.Familias(json);
                motivo = null;
                return true;
            }
            catch (ArgumentException ex)
            {
                motivo = ex.Message;
                return false;
            }
        }

        private static bool EsExpresionValida(string patron)
        {
            try
            {
                ReglaRespuestaAsesor.ExpresionMedicacion(patron);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        internal static bool JsonIgual(string guardado, JToken nuevo)
        {
            bool nuloGuardado = string.IsNullOrWhiteSpace(guardado);
            bool nuloNuevo = TextoPython.EsNulo(nuevo);
            if (nuloGuardado || nuloNuevo)
            {
                return nuloGuardado && nuloNuevo;
            }
            try
            {
                return JToken.DeepEquals(TextoPython.Leer(guardado), nuevo);
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool NacidoEnLaApi(CriterioExistenteAsesor e) =>
            string.Equals(e.Origen?.Trim(), ReglaCriterioJuego.ORIGEN, StringComparison.OrdinalIgnoreCase) || ReglaTextoCriterioDuda.NacidoDeUnaDuda(e.Datos);

        public static PlanImportacionAsesor Comparar(PeticionImportacionAsesor p, ExistentesImportacionAsesor existentes)
        {
            PlanImportacionAsesor plan = new PlanImportacionAsesor();
            plan.Resultado.Ensayo = p.Ensayo;
            existentes = existentes ?? new ExistentesImportacionAsesor();

            if (p.Fichas != null)
            {
                Dictionary<string, FichaExistenteAsesor> hay = existentes.Fichas.ToDictionary(f => f.Producto.Trim(), StringComparer.OrdinalIgnoreCase);
                HashSet<string> vienen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (FichaImportacionAsesor f in p.Fichas)
                {
                    f.Producto = f.Producto.Trim();
                    vienen.Add(f.Producto);
                    if (!hay.TryGetValue(f.Producto, out FichaExistenteAsesor e))
                    {
                        plan.FichasNuevas.Add(f);
                    }
                    else if (e.Activa && e.Texto == f.Texto && JsonIgual(e.Resumen, f.Resumen) && JsonIgual(e.Venta, f.Venta))
                    {
                        plan.Resultado.Fichas.Iguales++;
                    }
                    else
                    {
                        plan.FichasCambiadas.Add(f);
                    }
                }
                if (p.DesactivarLasQueNoVengan)
                {
                    plan.FichasDesactivar = existentes.Fichas.Where(e => e.Activa && !vienen.Contains(e.Producto.Trim())).Select(e => e.Producto.Trim()).ToList();
                }
            }
            if (p.Criterios != null)
            {
                Dictionary<string, CriterioExistenteAsesor> hay = existentes.Criterios.ToDictionary(c => c.Clave.Trim(), StringComparer.OrdinalIgnoreCase);
                HashSet<string> vienen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (CriterioImportacionAsesor c in p.Criterios)
                {
                    c.Clave = c.Clave.Trim();
                    c.Origen = c.Origen.Trim();
                    vienen.Add(c.Clave);
                    if (!hay.TryGetValue(c.Clave, out CriterioExistenteAsesor e))
                    {
                        plan.CriteriosNuevos.Add(c);
                    }
                    else if (NacidoEnLaApi(e))
                    {
                        // Un criterio nacido del juego o de una duda técnica no lo pisa una importación
                        plan.Resultado.Criterios.Iguales++;
                    }
                    else if (e.Activo && e.Origen?.Trim() == c.Origen && JsonIgual(e.Datos, c.Datos))
                    {
                        plan.Resultado.Criterios.Iguales++;
                    }
                    else
                    {
                        plan.CriteriosCambiados.Add(c);
                    }
                }
                if (p.DesactivarLasQueNoVengan)
                {
                    // Los del juego y los de las dudas técnicas no vienen en la importación (nacen aquí): no se desactivan por no venir
                    plan.CriteriosDesactivar = existentes.Criterios
                        .Where(e => e.Activo && !vienen.Contains(e.Clave.Trim()) && !NacidoEnLaApi(e))
                        .Select(e => e.Clave.Trim()).ToList();
                }
            }
            if (p.Textos != null)
            {
                Dictionary<string, TextoExistenteAsesor> hay = existentes.Textos.ToDictionary(t => t.Clave.Trim(), StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string> t in p.Textos)
                {
                    string clave = t.Key.Trim().ToUpperInvariant();
                    hay.TryGetValue(clave, out TextoExistenteAsesor e);
                    if (e?.Vigente == t.Value)
                    {
                        plan.Resultado.Textos.Iguales++;
                        continue;
                    }
                    plan.TextosNuevos.Add(new TextoVigenteAsesor { Clave = clave, Version = (e?.UltimaVersion ?? 0) + 1, Texto = t.Value });
                    if (e == null) plan.Resultado.Textos.Nuevas++;
                    else plan.Resultado.Textos.Cambiadas++;
                }
            }
            plan.Resultado.Fichas.Nuevas = plan.FichasNuevas.Count;
            plan.Resultado.Fichas.Cambiadas = plan.FichasCambiadas.Count;
            plan.Resultado.Fichas.Desactivadas = plan.FichasDesactivar.Count;
            plan.Resultado.Criterios.Nuevas = plan.CriteriosNuevos.Count;
            plan.Resultado.Criterios.Cambiadas = plan.CriteriosCambiados.Count;
            plan.Resultado.Criterios.Desactivadas = plan.CriteriosDesactivar.Count;
            return plan;
        }
    }

    public interface IImportadorAsesor
    {
        Task<ExistentesImportacionAsesor> LeerExistentesAsync();
        /// <summary>Todo o nada.</summary>
        Task AplicarAsync(PlanImportacionAsesor plan, string usuario);
    }

    /// <summary>La escritura de la importación, todo o nada por <see cref="UnidadDeTrabajo.TodoONadaAsync(DbContext, string, Func{IUnidadDeTrabajo, Task}, Func{Task{string}})"/>.</summary>
    public class ImportadorAsesorSql : IImportadorAsesor, IDisposable
    {
        private readonly NVEntities db;

        public ImportadorAsesorSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public async Task<ExistentesImportacionAsesor> LeerExistentesAsync()
        {
            try
            {
                return new ExistentesImportacionAsesor
                {
                    Fichas = await db.Database.SqlQuery<FichaExistenteAsesor>(
                        "SELECT RTRIM(Producto) AS Producto, Texto, Resumen, Venta, Activa FROM dbo.BuscadorAsesorFichas").ToListAsync().ConfigureAwait(false),
                    Criterios = await db.Database.SqlQuery<CriterioExistenteAsesor>(
                        "SELECT RTRIM(Clave) AS Clave, RTRIM(Origen) AS Origen, Datos, Activo FROM dbo.BuscadorAsesorCriterios").ToListAsync().ConfigureAwait(false),
                    Textos = await db.Database.SqlQuery<TextoExistenteAsesor>(@"
SELECT RTRIM(t.Clave) AS Clave, MAX(t.Version) AS UltimaVersion,
       (SELECT TOP 1 v.Texto FROM dbo.BuscadorAsesorTextos v WHERE v.Clave = t.Clave AND v.Vigente = 1 ORDER BY v.Version DESC) AS Vigente
FROM dbo.BuscadorAsesorTextos t GROUP BY t.Clave").ToListAsync().ConfigureAwait(false)
                };
            }
            catch (Exception ex) when (RepositorioAsesorSql.EsSinTablas(ex))
            {
                throw new AsesorSinTablasException(ex);
            }
        }

        public void Dispose() => db.Dispose();

        private static object Nulo(string s) => (object)s ?? DBNull.Value;

        public async Task AplicarAsync(PlanImportacionAsesor plan, string usuario)
        {
            string quien = usuario == null ? "API" : usuario.Length > 50 ? usuario.Substring(0, 50) : usuario;
            try
            {
                await UnidadDeTrabajo.TodoONadaAsync(db, "Importar el asesor del buscador", async u =>
                {
                    foreach (FichaImportacionAsesor f in plan.FichasNuevas.Concat(plan.FichasCambiadas))
                    {
                        await db.Database.ExecuteSqlCommandAsync(@"
UPDATE dbo.BuscadorAsesorFichas SET Texto = @texto, Resumen = @resumen, Venta = @venta, Activa = 1, Usuario = @usuario, Fecha = GETDATE()
WHERE Producto = @producto;
IF @@ROWCOUNT = 0
    INSERT dbo.BuscadorAsesorFichas (Producto, Texto, Resumen, Venta, Activa, Usuario) VALUES (@producto, @texto, @resumen, @venta, 1, @usuario);",
                            new SqlParameter("@producto", f.Producto), new SqlParameter("@texto", f.Texto),
                            new SqlParameter("@resumen", Nulo(TextoPython.Guardar(f.Resumen))), new SqlParameter("@venta", Nulo(TextoPython.Guardar(f.Venta))),
                            new SqlParameter("@usuario", quien)).ConfigureAwait(false);
                    }
                    foreach (string producto in plan.FichasDesactivar)
                    {
                        await db.Database.ExecuteSqlCommandAsync(
                            "UPDATE dbo.BuscadorAsesorFichas SET Activa = 0, Usuario = @usuario, Fecha = GETDATE() WHERE Producto = @producto AND Activa = 1",
                            new SqlParameter("@producto", producto), new SqlParameter("@usuario", quien)).ConfigureAwait(false);
                    }
                    foreach (CriterioImportacionAsesor c in plan.CriteriosNuevos.Concat(plan.CriteriosCambiados))
                    {
                        await db.Database.ExecuteSqlCommandAsync(@"
UPDATE dbo.BuscadorAsesorCriterios SET Origen = @origen, Datos = @datos, Activo = 1, Usuario = @usuario, Fecha = GETDATE()
WHERE Clave = @clave;
IF @@ROWCOUNT = 0
    INSERT dbo.BuscadorAsesorCriterios (Clave, Origen, Datos, Activo, Usuario) VALUES (@clave, @origen, @datos, 1, @usuario);",
                            new SqlParameter("@clave", c.Clave), new SqlParameter("@origen", c.Origen),
                            new SqlParameter("@datos", TextoPython.Guardar(c.Datos)), new SqlParameter("@usuario", quien)).ConfigureAwait(false);
                    }
                    foreach (string clave in plan.CriteriosDesactivar)
                    {
                        await db.Database.ExecuteSqlCommandAsync(
                            "UPDATE dbo.BuscadorAsesorCriterios SET Activo = 0, Usuario = @usuario, Fecha = GETDATE() WHERE Clave = @clave AND Activo = 1",
                            new SqlParameter("@clave", clave), new SqlParameter("@usuario", quien)).ConfigureAwait(false);
                    }
                    foreach (TextoVigenteAsesor t in plan.TextosNuevos)
                    {
                        await db.Database.ExecuteSqlCommandAsync(@"
UPDATE dbo.BuscadorAsesorTextos SET Vigente = 0 WHERE Clave = @clave AND Vigente = 1;
INSERT dbo.BuscadorAsesorTextos (Clave, Version, Texto, Vigente, Usuario) VALUES (@clave, @version, @texto, 1, @usuario);",
                            new SqlParameter("@clave", t.Clave), new SqlParameter("@version", t.Version), new SqlParameter("@texto", t.Texto),
                            new SqlParameter("@usuario", quien)).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }
            catch (Exception ex) when (RepositorioAsesorSql.EsSinTablas(ex))
            {
                throw new AsesorSinTablasException(ex);
            }
        }
    }
}
