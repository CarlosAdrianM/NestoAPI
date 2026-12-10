using System;
using System.Collections.Generic;
using System.Data;

namespace NestoAPI.Infraestructure.Diagnostico.EscriturasAMedias
{
    // Incidencia 1629 (Carlos 10/12/26): red de seguridad contra datos a medias, capa 1. Ver docs/claude/plataforma-avisos.md.

    /// <summary>Qué hace un comando SQL, para el detector de escrituras a medias.</summary>
    public enum TipoEscritura
    {
        Ninguna,
        Insert,
        Update,
        Delete,
        Merge,
        Exec
    }

    /// <summary>Un comando ya clasificado: tipo y tabla o procedimiento (último trozo del nombre, sin corchetes ni esquema).</summary>
    public struct ComandoClasificado
    {
        public TipoEscritura Tipo { get; set; }
        public string Objeto { get; set; }

        /// <summary>Tabla temporal (#t) o variable de tabla (@t): son de la sesión, no dejan nada a medias.</summary>
        public bool EsTemporal => !string.IsNullOrEmpty(Objeto) && (Objeto[0] == '#' || Objeto[0] == '@');

        /// <summary>Escritura que interesa al detector (no temporal).</summary>
        public bool EsEscritura => Tipo != TipoEscritura.Ninguna && !EsTemporal;

        public static ComandoClasificado Ninguno => new ComandoClasificado { Tipo = TipoEscritura.Ninguna };

        /// <summary>«I», «U», «D», «M» o «EXEC».</summary>
        public string Letra
        {
            get
            {
                switch (Tipo)
                {
                    case TipoEscritura.Insert: return "I";
                    case TipoEscritura.Update: return "U";
                    case TipoEscritura.Delete: return "D";
                    case TipoEscritura.Merge: return "M";
                    case TipoEscritura.Exec: return "EXEC";
                    default: return "SQL";
                }
            }
        }
    }

    /// <summary>
    /// Clasifica el texto de un comando SQL SIN regex y sin copiar el texto: se ejecuta en CADA comando de EF de la API, así que el caso común
    /// (una consulta de EF, que empieza por SELECT) se resuelve leyendo la primera palabra. Solo lo que no empieza por SELECT ni por una
    /// escritura (IF, BEGIN, WITH, «(»…) se recorre, como mucho <see cref="MAXIMO_RECORRIDO"/> caracteres. Nunca lanza.
    /// Delante de la escritura se saltan espacios, comentarios y sentencias SET/DECLARE de una línea (EF pone
    /// «DECLARE @generated_keys table(...)» delante de algunos INSERT).
    /// </summary>
    public static class ClasificadorComandosSql
    {
        public const int MAXIMO_RECORRIDO = 8000;
        private const int MAXIMO_SENTENCIAS_SALTADAS = 20;

        private static readonly HashSet<string> palabrasReservadas = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "WITH", "IF", "ELSE", "BEGIN", "END", "WHILE", "RETURN", "PRINT", "RAISERROR", "THROW", "CREATE", "ALTER", "DROP",
            "COMMIT", "ROLLBACK", "SAVE", "GRANT", "REVOKE", "DENY", "DBCC", "OPEN", "FETCH", "CLOSE", "DEALLOCATE", "BULK", "WAITFOR",
            "GOTO", "USE", "SET", "DECLARE", "INSERT", "UPDATE", "DELETE", "MERGE", "EXEC", "EXECUTE", "TRUNCATE", "FROM", "WHERE", "AND",
            "OR", "ON", "JOIN", "INNER", "LEFT", "RIGHT", "FULL", "OUTER", "CROSS", "APPLY", "AS", "IN", "IS", "NOT", "NULL", "BY", "ORDER",
            "GROUP", "HAVING", "CASE", "WHEN", "THEN", "TOP", "INTO", "VALUES", "OUTPUT", "UNION", "ALL", "EXISTS", "USING", "MATCHED",
            "NOLOCK", "ROWLOCK", "UPDLOCK", "HOLDLOCK", "READPAST", "TABLOCK", "TABLOCKX", "XLOCK", "DISTINCT", "LIKE", "BETWEEN", "TRAN",
            "TRANSACTION", "OPTION", "OVER", "PARTITION"
        };

        public static ComandoClasificado Clasificar(string texto, CommandType tipoComando)
        {
            try
            {
                if (string.IsNullOrEmpty(texto))
                {
                    return ComandoClasificado.Ninguno;
                }
                if (tipoComando == CommandType.StoredProcedure)
                {
                    int j = 0;
                    List<string> partes = LeerNombre(texto, ref j, Math.Min(texto.Length, MAXIMO_RECORRIDO));
                    return partes == null ? ComandoClasificado.Ninguno : Escritura(TipoEscritura.Exec, Ultima(partes));
                }
                if (tipoComando == CommandType.TableDirect)
                {
                    return ComandoClasificado.Ninguno;
                }
                return ClasificarTexto(texto, 0);
            }
            catch
            {
                return ComandoClasificado.Ninguno;
            }
        }

        private static ComandoClasificado ClasificarTexto(string texto, int profundidad)
        {
            int n = Math.Min(texto.Length, MAXIMO_RECORRIDO);
            int i = 0;
            bool primeraSentencia = true;
            for (int vuelta = 0; vuelta < MAXIMO_SENTENCIAS_SALTADAS; vuelta++)
            {
                SaltarEspacios(texto, ref i, n);
                if (i >= n)
                {
                    return ComandoClasificado.Ninguno;
                }
                if (texto[i] == ';')
                {
                    i++;
                    continue;
                }
                int inicio = i;
                string palabra = LeerPalabra(texto, ref i, n);
                if (palabra == null)
                {
                    return Recorrer(texto, inicio, n, profundidad);
                }
                switch (palabra.ToUpperInvariant())
                {
                    case "SELECT":
                        return ComandoClasificado.Ninguno;
                    case "SET":
                    case "DECLARE":
                        SaltarSentenciaDeUnaLinea(texto, ref i, n);
                        primeraSentencia = false;
                        continue;
                    case "INSERT":
                    case "UPDATE":
                    case "DELETE":
                    case "MERGE":
                    case "EXEC":
                    case "EXECUTE":
                    case "TRUNCATE":
                        ComandoClasificado leido = LeerEscritura(texto, palabra, ref i, n, profundidad);
                        return leido.EsEscritura ? leido : Recorrer(texto, i, n, profundidad);
                    default:
                        // «prdCrearPedidoCmpAuto @a, @b»: la primera sentencia de un lote puede ser un procedimiento sin EXEC
                        if (primeraSentencia && !palabrasReservadas.Contains(palabra) && palabra[0] != '@' && palabra[0] != '#')
                        {
                            int j = inicio;
                            List<string> partes = LeerNombre(texto, ref j, n);
                            if (partes != null && SiguienteEsFinDeNombreDeProcedimiento(texto, j, n))
                            {
                                return Escritura(TipoEscritura.Exec, Ultima(partes));
                            }
                        }
                        return Recorrer(texto, inicio, n, profundidad);
                }
            }
            return ComandoClasificado.Ninguno;
        }

        /// <summary>Busca la primera escritura no temporal del texto (IF … INSERT, BEGIN … UPDATE, EXEC sp_executesql N'UPDATE …').</summary>
        private static ComandoClasificado Recorrer(string texto, int desde, int n, int profundidad)
        {
            int i = desde;
            while (i < n)
            {
                SaltarEspacios(texto, ref i, n);
                if (i >= n)
                {
                    break;
                }
                char c = texto[i];
                if (c == '\'')
                {
                    SaltarLiteral(texto, ref i, n);
                    continue;
                }
                if ((c == 'N' || c == 'n') && i + 1 < n && texto[i + 1] == '\'')
                {
                    i++;
                    SaltarLiteral(texto, ref i, n);
                    continue;
                }
                if (c == '[')
                {
                    SaltarCorchete(texto, ref i, n);
                    continue;
                }
                if (EmpiezaPalabra(c))
                {
                    string palabra = LeerPalabra(texto, ref i, n);
                    switch (palabra.ToUpperInvariant())
                    {
                        case "INSERT":
                        case "UPDATE":
                        case "DELETE":
                        case "MERGE":
                        case "EXEC":
                        case "EXECUTE":
                        case "TRUNCATE":
                            ComandoClasificado leido = LeerEscritura(texto, palabra, ref i, n, profundidad);
                            if (leido.EsEscritura)
                            {
                                return leido;
                            }
                            break;
                    }
                    continue;
                }
                i++;
            }
            return ComandoClasificado.Ninguno;
        }

        private static ComandoClasificado LeerEscritura(string texto, string palabra, ref int i, int n, int profundidad)
        {
            switch (palabra.ToUpperInvariant())
            {
                case "INSERT":
                    SaltarTop(texto, ref i, n);
                    SaltarPalabraSiEs(texto, ref i, n, "INTO");
                    return Tabla(TipoEscritura.Insert, texto, ref i, n, false);
                case "UPDATE":
                    SaltarTop(texto, ref i, n);
                    return Tabla(TipoEscritura.Update, texto, ref i, n, true);
                case "DELETE":
                    SaltarTop(texto, ref i, n);
                    bool conFrom = SaltarPalabraSiEs(texto, ref i, n, "FROM");
                    return Tabla(TipoEscritura.Delete, texto, ref i, n, !conFrom);
                case "MERGE":
                    SaltarTop(texto, ref i, n);
                    SaltarPalabraSiEs(texto, ref i, n, "INTO");
                    return Tabla(TipoEscritura.Merge, texto, ref i, n, false);
                case "TRUNCATE":
                    SaltarPalabraSiEs(texto, ref i, n, "TABLE");
                    return Tabla(TipoEscritura.Delete, texto, ref i, n, false);
                default:
                    return LeerExec(texto, ref i, n, profundidad);
            }
        }

        private static ComandoClasificado LeerExec(string texto, ref int i, int n, int profundidad)
        {
            SaltarEspacios(texto, ref i, n);
            if (i >= n)
            {
                return ComandoClasificado.Ninguno;
            }
            if (texto[i] == '(')
            {
                return Escritura(TipoEscritura.Exec, "(dinámico)");
            }
            if (texto[i] == '@')
            {
                // EXEC @Resultado = prdAlgo … o EXEC @sql (dinámico)
                int antes = i;
                _ = LeerPalabra(texto, ref i, n);
                SaltarEspacios(texto, ref i, n);
                if (i < n && texto[i] == '=')
                {
                    i++;
                }
                else
                {
                    i = antes;
                    _ = LeerPalabra(texto, ref i, n);
                    return Escritura(TipoEscritura.Exec, "(dinámico)");
                }
            }
            List<string> partes = LeerNombre(texto, ref i, n);
            if (partes == null)
            {
                return ComandoClasificado.Ninguno;
            }
            string nombre = Ultima(partes);
            if (string.Equals(nombre, "sp_executesql", StringComparison.OrdinalIgnoreCase))
            {
                if (profundidad > 0)
                {
                    return ComandoClasificado.Ninguno;
                }
                string interior = LeerSiguienteLiteral(texto, ref i, n);
                return interior == null ? ComandoClasificado.Ninguno : ClasificarTexto(interior, profundidad + 1);
            }
            return Escritura(TipoEscritura.Exec, nombre);
        }

        private static ComandoClasificado Tabla(TipoEscritura tipo, string texto, ref int i, int n, bool puedeSerAlias)
        {
            List<string> partes = LeerNombre(texto, ref i, n);
            if (partes == null)
            {
                return ComandoClasificado.Ninguno;
            }
            string objeto = Ultima(partes);
            if (puedeSerAlias && partes.Count == 1 && objeto[0] != '#' && objeto[0] != '@')
            {
                // UPDATE l SET … FROM LinPedidoVta l / DELETE m FROM dbo.Modificaciones AS m
                string tabla = ResolverAlias(texto, i, n, objeto);
                if (tabla != null)
                {
                    objeto = tabla;
                }
            }
            return Escritura(tipo, objeto);
        }

        private static string ResolverAlias(string texto, int desde, int n, string alias)
        {
            int i = desde;
            List<string> anterior = null;
            List<string> anteriorAlAs = null;
            bool anteriorEsAs = false;
            while (i < n)
            {
                int antes = i;
                SaltarEspacios(texto, ref i, n);
                if (i >= n)
                {
                    break;
                }
                char c = texto[i];
                if (c == '\'')
                {
                    SaltarLiteral(texto, ref i, n);
                    anterior = null;
                    anteriorEsAs = false;
                    continue;
                }
                if (c == '[' || EmpiezaPalabra(c))
                {
                    List<string> partes = LeerNombre(texto, ref i, n);
                    if (partes == null)
                    {
                        i = antes + 1;
                        continue;
                    }
                    if (partes.Count == 1 && string.Equals(partes[0], alias, StringComparison.OrdinalIgnoreCase))
                    {
                        List<string> tabla = anteriorEsAs ? anteriorAlAs : anterior;
                        if (tabla != null && !(tabla.Count == 1 && palabrasReservadas.Contains(tabla[0])))
                        {
                            return Ultima(tabla);
                        }
                    }
                    if (partes.Count == 1 && string.Equals(partes[0], "AS", StringComparison.OrdinalIgnoreCase))
                    {
                        anteriorAlAs = anterior;
                        anteriorEsAs = true;
                    }
                    else
                    {
                        anteriorEsAs = false;
                    }
                    anterior = partes;
                    continue;
                }
                anterior = null;
                anteriorEsAs = false;
                i++;
            }
            return null;
        }

        #region Lectura

        private static ComandoClasificado Escritura(TipoEscritura tipo, string objeto) => new ComandoClasificado { Tipo = tipo, Objeto = objeto };

        private static string Ultima(List<string> partes) => partes[partes.Count - 1];

        private static bool EmpiezaPalabra(char c) => char.IsLetter(c) || c == '_' || c == '@' || c == '#';

        private static bool SiguePalabra(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '@' || c == '#' || c == '$';

        private static void SaltarEspacios(string texto, ref int i, int n)
        {
            while (i < n)
            {
                char c = texto[i];
                if (char.IsWhiteSpace(c))
                {
                    i++;
                }
                else if (c == '-' && i + 1 < n && texto[i + 1] == '-')
                {
                    while (i < n && texto[i] != '\n')
                    {
                        i++;
                    }
                }
                else if (c == '/' && i + 1 < n && texto[i + 1] == '*')
                {
                    int fin = texto.IndexOf("*/", i + 2, n - (i + 2), StringComparison.Ordinal);
                    i = fin < 0 ? n : fin + 2;
                }
                else
                {
                    return;
                }
            }
        }

        private static string LeerPalabra(string texto, ref int i, int n)
        {
            if (i >= n || !EmpiezaPalabra(texto[i]))
            {
                return null;
            }
            int inicio = i;
            i++;
            while (i < n && SiguePalabra(texto[i]))
            {
                i++;
            }
            return texto.Substring(inicio, i - inicio);
        }

        /// <summary>Nombre de una o varias partes ([dbo].[Tabla], dbo.Tabla, Tabla, #t, @t). Null si no hay nombre.</summary>
        private static List<string> LeerNombre(string texto, ref int i, int n)
        {
            SaltarEspacios(texto, ref i, n);
            var partes = new List<string>(3);
            while (i < n)
            {
                string parte;
                if (texto[i] == '[')
                {
                    int inicio = i + 1;
                    SaltarCorchete(texto, ref i, n);
                    int fin = i - 1;
                    parte = fin > inicio ? texto.Substring(inicio, fin - inicio).Replace("]]", "]") : string.Empty;
                }
                else if (texto[i] == '"')
                {
                    int inicio = i + 1;
                    int fin = texto.IndexOf('"', inicio, n - inicio);
                    if (fin < 0)
                    {
                        return partes.Count > 0 ? partes : null;
                    }
                    parte = texto.Substring(inicio, fin - inicio);
                    i = fin + 1;
                }
                else
                {
                    parte = LeerPalabra(texto, ref i, n);
                    if (parte == null)
                    {
                        break;
                    }
                }
                partes.Add(parte);
                if (i < n && texto[i] == '.' && partes.Count < 4)
                {
                    i++;
                    continue;
                }
                break;
            }
            return partes.Count > 0 && partes[partes.Count - 1].Length > 0 ? partes : null;
        }

        /// <summary>Tras «prdX» viene un parámetro, un fin de línea o el final: no «prdX(» ni «x = …».</summary>
        private static bool SiguienteEsFinDeNombreDeProcedimiento(string texto, int i, int n)
        {
            while (i < n && (texto[i] == ' ' || texto[i] == '\t'))
            {
                i++;
            }
            return i >= n || texto[i] == '@' || texto[i] == '\r' || texto[i] == '\n' || texto[i] == ';' || texto[i] == '\'' || char.IsDigit(texto[i])
                || (texto[i] == 'N' && i + 1 < n && texto[i + 1] == '\'');
        }

        private static bool SaltarPalabraSiEs(string texto, ref int i, int n, string esperada)
        {
            int antes = i;
            SaltarEspacios(texto, ref i, n);
            string palabra = LeerPalabra(texto, ref i, n);
            if (palabra != null && string.Equals(palabra, esperada, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            i = antes;
            return false;
        }

        private static void SaltarTop(string texto, ref int i, int n)
        {
            if (!SaltarPalabraSiEs(texto, ref i, n, "TOP"))
            {
                return;
            }
            SaltarEspacios(texto, ref i, n);
            if (i < n && texto[i] == '(')
            {
                int fin = texto.IndexOf(')', i, n - i);
                i = fin < 0 ? n : fin + 1;
            }
            else
            {
                while (i < n && char.IsDigit(texto[i]))
                {
                    i++;
                }
            }
            _ = SaltarPalabraSiEs(texto, ref i, n, "PERCENT");
        }

        private static void SaltarLiteral(string texto, ref int i, int n)
        {
            i++; // la comilla de apertura
            while (i < n)
            {
                if (texto[i] == '\'')
                {
                    if (i + 1 < n && texto[i + 1] == '\'')
                    {
                        i += 2;
                        continue;
                    }
                    i++;
                    return;
                }
                i++;
            }
        }

        private static void SaltarCorchete(string texto, ref int i, int n)
        {
            i++; // [
            while (i < n)
            {
                if (texto[i] == ']')
                {
                    if (i + 1 < n && texto[i + 1] == ']')
                    {
                        i += 2;
                        continue;
                    }
                    i++;
                    return;
                }
                i++;
            }
        }

        /// <summary>Hasta «;» o fin de línea fuera de paréntesis y literales («SET NOCOUNT ON;», «DECLARE @t table(...)»).</summary>
        private static void SaltarSentenciaDeUnaLinea(string texto, ref int i, int n)
        {
            int parentesis = 0;
            while (i < n)
            {
                char c = texto[i];
                if (c == '\'')
                {
                    SaltarLiteral(texto, ref i, n);
                    continue;
                }
                if (c == '(')
                {
                    parentesis++;
                }
                else if (c == ')' && parentesis > 0)
                {
                    parentesis--;
                }
                else if (parentesis == 0 && (c == ';' || c == '\n'))
                {
                    i++;
                    return;
                }
                i++;
            }
        }

        /// <summary>El contenido del siguiente literal ('…' o N'…'), con las comillas dobladas ya simples. Null si no hay.</summary>
        private static string LeerSiguienteLiteral(string texto, ref int i, int n)
        {
            SaltarEspacios(texto, ref i, n);
            if (i < n && (texto[i] == 'N' || texto[i] == 'n') && i + 1 < n && texto[i + 1] == '\'')
            {
                i++;
            }
            if (i >= n || texto[i] != '\'')
            {
                return null;
            }
            int inicio = i + 1;
            SaltarLiteral(texto, ref i, n);
            int fin = Math.Max(inicio, i - 1);
            return texto.Substring(inicio, fin - inicio).Replace("''", "'");
        }

        #endregion
    }
}
