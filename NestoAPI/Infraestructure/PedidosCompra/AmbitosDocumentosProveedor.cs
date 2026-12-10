using NestoAPI.Infrastructure;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Security.Principal;
using System.Text;

namespace NestoAPI.Infraestructure.PedidosCompra
{
    // ------------------------------------------------------------------------------------------------------------------
    // Documentos de proveedor: quién ve cada uno (Carlos 10/12/26). Lo decide su ÁMBITO, texto libre y ampliable sin tocar el esquema ni el
    // código: «Compras» (lo que llega a compras@ o sube Compras), «Administracion» (acreedores, lo que sube Administración y las facturas de
    // Meta) y «Profesores» (las facturas de los profesores de los cursos). Qué más grupos o usuarios ven cada ámbito sale de ParametrosUsuario
    // «(defecto)», empresa 1: Compras.Documentos.Ambito.{Ambito} = lista separada por comas o punto y coma de grupos o usuarios (sin dominio).
    // Reglas fijas: Administración, Dirección e Informática ven TODOS los ámbitos siempre; Compras ve «Compras»; Almacén y Vendedores no ven
    // ninguno (un parámetro que los nombre como GRUPO no les da nada; un usuario con su login, sí). Un ámbito sin fila lo ven solo los tres de
    // siempre (y Compras, si es «Compras»).
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Quién pregunta: su login y sus grupos, sin dominio.</summary>
    public class UsuarioDocumentos
    {
        public UsuarioDocumentos(string login, IEnumerable<string> grupos)
        {
            Login = SinDominio(login);
            Grupos = new HashSet<string>((grupos ?? Enumerable.Empty<string>()).Select(SinDominio).Where(g => !string.IsNullOrEmpty(g)),
                StringComparer.OrdinalIgnoreCase);
        }

        public string Login { get; }
        public HashSet<string> Grupos { get; }

        public bool EnGrupo(string grupo) => !string.IsNullOrWhiteSpace(grupo) && Grupos.Contains(grupo.Trim());

        public static UsuarioDocumentos Desde(IPrincipal principal)
        {
            if (principal == null)
            {
                return new UsuarioDocumentos(null, null);
            }
            IEnumerable<string> grupos = principal is ClaimsPrincipal claims
                ? claims.Claims.Where(c => c.Type == ClaimTypes.Role && !string.IsNullOrEmpty(c.Value)).Select(c => c.Value)
                : Enumerable.Empty<string>();
            return new UsuarioDocumentos(principal.Identity?.Name, grupos);
        }

        public static string SinDominio(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return null;
            }
            string limpio = texto.Trim();
            int barra = limpio.LastIndexOf('\\');
            return barra >= 0 ? limpio.Substring(barra + 1).Trim() : limpio;
        }
    }

    public static class AmbitosDocumento
    {
        public const string COMPRAS = "Compras";
        public const string ADMINISTRACION = "Administracion";
        public const string PROFESORES = "Profesores";

        /// <summary>La fila sin ámbito (antes del script A): las 13 de Meta y lo subido antes, que el script pasa a «Administracion».</summary>
        public const string DE_LAS_FILAS_SIN_AMBITO = ADMINISTRACION;

        public const string PREFIJO_PARAMETRO = "Compras.Documentos.Ambito.";
        public const int LONGITUD_MAXIMA = 30;

        /// <summary>Los que existen aunque no tengan fila de parámetro, en este orden.</summary>
        public static IReadOnlyList<string> Conocidos { get; } = new[] { COMPRAS, ADMINISTRACION, PROFESORES };

        /// <summary>
        /// El ámbito escrito como lo guardamos: sin espacios alrededor y, si coincide sin tildes ni mayúsculas con uno conocido o con uno de
        /// los parámetros, como ese. Null si viene vacío o es más largo de lo que cabe.
        /// </summary>
        public static string Normalizar(string ambito, IEnumerable<string> otros = null)
        {
            if (string.IsNullOrWhiteSpace(ambito))
            {
                return null;
            }
            string limpio = ambito.Trim();
            if (limpio.Length > LONGITUD_MAXIMA)
            {
                return null;
            }
            string clave = Clave(limpio);
            foreach (string conocido in Conocidos.Concat(otros ?? Enumerable.Empty<string>()))
            {
                if (Clave(conocido) == clave)
                {
                    return conocido;
                }
            }
            return limpio;
        }

        public static bool Iguales(string a, string b) =>
            !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) && Clave(a) == Clave(b);

        /// <summary>Sin tildes ni mayúsculas (para comparar «Administración» con «Administracion»).</summary>
        internal static string Clave(string texto)
        {
            if (string.IsNullOrWhiteSpace(texto))
            {
                return string.Empty;
            }
            string descompuesto = texto.Trim().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(descompuesto.Length);
            foreach (char c in descompuesto)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                {
                    sb.Append(c);
                }
            }
            return sb.ToString().Normalize(NormalizationForm.FormC).ToUpperInvariant();
        }
    }

    /// <summary>Lo leído de ParametrosUsuario: ámbito → lista de grupos o usuarios (sin dominio).</summary>
    public class ParametrosAmbitosDocumentos
    {
        public Dictionary<string, List<string>> Lectores { get; } = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Los conocidos y los que tienen fila de parámetro, sin repetir.</summary>
        public List<string> Ambitos()
        {
            var lista = new List<string>(AmbitosDocumento.Conocidos);
            foreach (string ambito in Lectores.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                if (!lista.Any(a => AmbitosDocumento.Iguales(a, ambito)))
                {
                    lista.Add(ambito);
                }
            }
            return lista;
        }

        public List<string> De(string ambito) =>
            Lectores.Where(par => AmbitosDocumento.Iguales(par.Key, ambito)).SelectMany(par => par.Value).ToList();

        /// <summary>Desde las filas (clave completa → valor). Las claves que no empiezan por el prefijo se ignoran.</summary>
        public static ParametrosAmbitosDocumentos Desde(IDictionary<string, string> filas)
        {
            var p = new ParametrosAmbitosDocumentos();
            if (filas == null)
            {
                return p;
            }
            foreach (KeyValuePair<string, string> fila in filas)
            {
                string clave = fila.Key?.Trim();
                if (string.IsNullOrEmpty(clave) || !clave.StartsWith(AmbitosDocumento.PREFIJO_PARAMETRO, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string ambito = clave.Substring(AmbitosDocumento.PREFIJO_PARAMETRO.Length).Trim();
                if (string.IsNullOrEmpty(ambito) || ambito.Length > AmbitosDocumento.LONGITUD_MAXIMA)
                {
                    continue;
                }
                List<string> lectores = string.IsNullOrWhiteSpace(fila.Value) ? new List<string>()
                    : fila.Value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(UsuarioDocumentos.SinDominio).Where(x => !string.IsNullOrEmpty(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                p.Lectores[AmbitosDocumento.Normalizar(ambito)] = lectores;
            }
            return p;
        }
    }

    /// <summary>LA REGLA, pura: quién ve, sube y quita los documentos de cada ámbito.</summary>
    public static class ReglaAmbitoDocumento
    {
        /// <summary>Ven todos los ámbitos, siempre.</summary>
        public static IReadOnlyList<string> GruposQueVenTodo { get; } = new[]
        {
            Constantes.GruposSeguridad.ADMINISTRACION, Constantes.GruposSeguridad.DIRECCION, Constantes.GruposSeguridad.INFORMATICA
        };

        /// <summary>Un parámetro no les da nada como grupo (sí a un usuario suyo nombrado por su login).</summary>
        public static IReadOnlyList<string> GruposSinDocumentos { get; } = new[]
        {
            Constantes.GruposSeguridad.ALMACEN, Constantes.GruposSeguridad.VENDEDORES
        };

        public static bool VeTodo(UsuarioDocumentos u) => u != null && GruposQueVenTodo.Any(u.EnGrupo);

        public static bool PuedeVer(UsuarioDocumentos u, string ambito, ParametrosAmbitosDocumentos p)
        {
            if (u == null || string.IsNullOrWhiteSpace(ambito))
            {
                return false;
            }
            if (VeTodo(u))
            {
                return true;
            }
            if (AmbitosDocumento.Iguales(ambito, AmbitosDocumento.COMPRAS) && u.EnGrupo(Constantes.GruposSeguridad.COMPRAS))
            {
                return true;
            }
            foreach (string lector in (p ?? new ParametrosAmbitosDocumentos()).De(ambito))
            {
                if (!string.IsNullOrEmpty(u.Login) && string.Equals(lector, u.Login, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                if (u.EnGrupo(lector) && !GruposSinDocumentos.Any(g => string.Equals(g, lector, StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Los ámbitos que ve, en el orden de <see cref="ParametrosAmbitosDocumentos.Ambitos"/>.</summary>
        public static List<string> Visibles(UsuarioDocumentos u, ParametrosAmbitosDocumentos p) =>
            (p ?? new ParametrosAmbitosDocumentos()).Ambitos().Where(a => PuedeVer(u, a, p)).ToList();

        /// <summary>
        /// El ámbito de lo que sube a mano si no elige: Administración → «Administracion», Compras → «Compras», y si no, el primero que vea
        /// (Dirección e Informática: «Compras»). Null si no ve ninguno (no puede subir).
        /// </summary>
        public static string PorDefecto(UsuarioDocumentos u, ParametrosAmbitosDocumentos p)
        {
            if (u == null)
            {
                return null;
            }
            if (u.EnGrupo(Constantes.GruposSeguridad.ADMINISTRACION))
            {
                return AmbitosDocumento.ADMINISTRACION;
            }
            if (u.EnGrupo(Constantes.GruposSeguridad.COMPRAS))
            {
                return AmbitosDocumento.COMPRAS;
            }
            return Visibles(u, p).FirstOrDefault();
        }

        /// <summary>
        /// Quitar (borrado lógico, siempre con motivo y rastro en Modificaciones): quien ve el ámbito y es Administración, Dirección o
        /// Informática, cualquiera; Compras (Carlos 10/12/26), CUALQUIER documento del ámbito «Compras», lo subiera quien lo subiera o llegara
        /// por correo, y en otro ámbito que vea, solo lo que subió él.
        /// </summary>
        public static bool PuedeQuitar(UsuarioDocumentos u, string ambito, string subidoPor, ParametrosAmbitosDocumentos p)
        {
            if (!PuedeVer(u, ambito, p))
            {
                return false;
            }
            if (VeTodo(u))
            {
                return true;
            }
            if (!u.EnGrupo(Constantes.GruposSeguridad.COMPRAS))
            {
                return false;
            }
            if (AmbitosDocumento.Iguales(ambito, AmbitosDocumento.COMPRAS))
            {
                return true;
            }
            return !string.IsNullOrEmpty(u.Login)
                && string.Equals(UsuarioDocumentos.SinDominio(subidoPor), u.Login, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Puede quitar alguno (para que Nesto sepa si enseñar el botón; el de cada documento lo dice PuedeQuitar en el listado).</summary>
        public static bool PuedeQuitarAlguno(UsuarioDocumentos u, ParametrosAmbitosDocumentos p) =>
            VeTodo(u) || (u != null && u.EnGrupo(Constantes.GruposSeguridad.COMPRAS));
    }

    /// <summary>Lee los parámetros de los ámbitos (con caché).</summary>
    public interface ILectorAmbitosDocumentos
    {
        ParametrosAmbitosDocumentos Leer();
    }

    /// <summary>
    /// ParametrosUsuario «(defecto)» de la empresa 1, claves Compras.Documentos.Ambito.*, UNA consulta y caché de 5 minutos. Si falla, sin
    /// parámetros (solo las reglas fijas) y a ELMAH.
    /// </summary>
    public class LectorAmbitosDocumentosSql : ILectorAmbitosDocumentos
    {
        internal static readonly TimeSpan DURACION_CACHE = TimeSpan.FromMinutes(5);

        internal const string SQL_PARAMETROS = @"SELECT RTRIM(Clave) AS Clave, RTRIM(ISNULL(Valor, '')) AS Valor FROM ParametrosUsuario WITH (NOLOCK)
WHERE Empresa = @empresa AND Usuario = '(defecto)' AND Clave LIKE 'Compras.Documentos.Ambito.%'";

        private static readonly object candado = new object();
        private static ParametrosAmbitosDocumentos guardados;
        private static DateTime caduca;

        public ParametrosAmbitosDocumentos Leer()
        {
            lock (candado)
            {
                if (guardados != null && DateTime.UtcNow < caduca)
                {
                    return guardados;
                }
            }
            ParametrosAmbitosDocumentos leidos;
            try
            {
                using (var db = new NVEntities())
                {
                    List<FilaParametroAmbito> filas = db.Database.SqlQuery<FilaParametroAmbito>(SQL_PARAMETROS,
                        new SqlParameter("@empresa", SqlDbType.Char, 3) { Value = Constantes.Empresas.EMPRESA_POR_DEFECTO }).ToList();
                    var valores = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (FilaParametroAmbito f in filas.Where(f => !string.IsNullOrWhiteSpace(f.Clave)))
                    {
                        valores[f.Clave.Trim()] = f.Valor;
                    }
                    leidos = ParametrosAmbitosDocumentos.Desde(valores);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception("[Documentos de proveedor] No se han podido leer los parámetros de los ámbitos (solo valen las reglas fijas): " + ex.Message, ex));
                return new ParametrosAmbitosDocumentos();
            }
            lock (candado)
            {
                guardados = leidos;
                caduca = DateTime.UtcNow + DURACION_CACHE;
            }
            return leidos;
        }
    }

    /// <summary>Una fila de ParametrosUsuario (para SqlQuery).</summary>
    public class FilaParametroAmbito
    {
        public string Clave { get; set; }
        public string Valor { get; set; }
    }
}
