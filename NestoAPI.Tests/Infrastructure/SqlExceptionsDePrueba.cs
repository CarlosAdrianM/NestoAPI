using System;
using System.Data.SqlClient;
using System.Linq;
using System.Reflection;

namespace NestoAPI.Tests.Infrastructure
{
    /// <summary>
    /// SqlException no tiene constructor público: se fabrica por reflection (SqlError interno + SqlErrorCollection interna +
    /// SqlException.CreateException), el mismo truco que ContabilidadServiceDeadlockTests, para los tests que lo necesiten.
    /// </summary>
    internal static class SqlExceptionsDePrueba
    {
        internal static SqlException Crear(int numero)
        {
            ConstructorInfo ctorError = typeof(SqlError).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)
                .OrderBy(c => c.GetParameters().Length)
                .First(c => c.GetParameters().Length >= 7 && c.GetParameters()[0].ParameterType == typeof(int));
            object[] argsError = ctorError.GetParameters().Select((p, i) =>
            {
                if (i == 0) return (object)numero;
                if (p.ParameterType == typeof(string)) return "test";
                if (p.ParameterType == typeof(byte)) return (byte)0;
                if (p.ParameterType == typeof(int)) return 0;
                if (p.ParameterType == typeof(uint)) return 0u;
                return null;
            }).ToArray();
            var error = (SqlError)ctorError.Invoke(argsError);

            var coleccion = (SqlErrorCollection)Activator.CreateInstance(typeof(SqlErrorCollection), nonPublic: true);
            _ = typeof(SqlErrorCollection)
                .GetMethod("Add", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(coleccion, new object[] { error });

            MethodInfo crear = typeof(SqlException)
                .GetMethod("CreateException", BindingFlags.NonPublic | BindingFlags.Static, null,
                    new[] { typeof(SqlErrorCollection), typeof(string) }, null);
            return (SqlException)crear.Invoke(null, new object[] { coleccion, "11.0.0" });
        }
    }
}
