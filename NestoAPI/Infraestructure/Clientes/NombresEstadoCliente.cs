using NestoAPI.Models;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// Nesto#656 / NestoApp#303 (sugerencia 1516 de Paloma, Carlos 30/11/26): el NOMBRE del estado de cada contacto («Visita de
    /// comercial», «Escuela»…) para pintarlo en pequeño en el buscador de clientes, que hasta ahora solo lo distinguía por el color del
    /// borde. Los nombres están en <c>dbo.EstadosCliente</c> (fuera del EDMX) y cambian casi nunca: UNA lectura por empresa, en memoria
    /// <see cref="DURACION_CACHE"/> (el patrón de <see cref="ClientesDistribuidores"/>). Se resuelve DESPUÉS de materializar la búsqueda,
    /// sin JOIN, para no tocar el plan de la consulta principal.
    /// <para>Sin lector configurado (las pruebas) o si la tabla no se puede leer, el nombre va null y la búsqueda sale igual; el fallo se
    /// registra en ELMAH una vez por empresa y ventana de caché (el fallo también se guarda, para no insistir en cada búsqueda).</para>
    /// </summary>
    public static class NombresEstadoCliente
    {
        public static readonly TimeSpan DURACION_CACHE = TimeSpan.FromMinutes(10);

        /// <summary>@p0 empresa.</summary>
        internal const string SQL_NOMBRES = @"
SELECT Número AS Numero, Descripción AS Descripcion FROM EstadosCliente WHERE Empresa = @p0";

        /// <summary>Una fila de <c>dbo.EstadosCliente</c> (para <c>SqlQuery</c>).</summary>
        public class FilaEstadoCliente
        {
            public short Numero { get; set; }
            public string Descripcion { get; set; }
        }

        private static readonly ConcurrentDictionary<string, Tuple<IReadOnlyDictionary<short, string>, DateTime>> cache =
            new ConcurrentDictionary<string, Tuple<IReadOnlyDictionary<short, string>, DateTime>>();
        private static Func<string, IEnumerable<FilaEstadoCliente>> lector;
        private static Action<Exception> registrar;
        private static Func<DateTime> reloj = () => DateTime.UtcNow;

        /// <summary>LA REGLA (pura): número → descripción recortada; las vacías no cuentan (null al buscar).</summary>
        internal static IReadOnlyDictionary<short, string> Componer(IEnumerable<FilaEstadoCliente> filas)
        {
            var nombres = new Dictionary<short, string>();
            foreach (FilaEstadoCliente fila in (filas ?? Enumerable.Empty<FilaEstadoCliente>()).Where(f => f != null))
            {
                string descripcion = fila.Descripcion?.Trim();
                if (!string.IsNullOrEmpty(descripcion) && !nombres.ContainsKey(fila.Numero))
                {
                    nombres.Add(fila.Numero, descripcion);
                }
            }
            return nombres;
        }

        /// <summary>Los nombres de una empresa (null si no se pueden leer o no hay lector). Nunca lanza.</summary>
        public static IReadOnlyDictionary<short, string> DeLaEmpresa(string empresa)
        {
            Func<string, IEnumerable<FilaEstadoCliente>> lectorActual = lector;
            if (lectorActual == null)
            {
                return null;
            }
            string clave = string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
            DateTime ahora = reloj();
            if (cache.TryGetValue(clave, out Tuple<IReadOnlyDictionary<short, string>, DateTime> guardado) && ahora < guardado.Item2)
            {
                return guardado.Item1;
            }
            IReadOnlyDictionary<short, string> nombres;
            try
            {
                nombres = Componer(lectorActual(clave));
            }
            catch (Exception ex)
            {
                try
                {
                    registrar?.Invoke(new Exception($"[EstadosCliente] No se han podido leer los nombres de los estados de la empresa {clave} " +
                        $"(el buscador de clientes sale sin ellos): {ex.Message}", ex));
                }
                catch
                {
                    // El registro nunca puede tumbar la búsqueda de clientes.
                }
                nombres = null;
            }
            cache[clave] = Tuple.Create(nombres, ahora + DURACION_CACHE);
            return nombres;
        }

        /// <summary>El nombre del estado de un contacto, o null si no se conoce. Nunca lanza.</summary>
        public static string Nombre(string empresa, short? estado)
        {
            if (!estado.HasValue)
            {
                return null;
            }
            IReadOnlyDictionary<short, string> nombres = DeLaEmpresa(empresa);
            return nombres != null && nombres.TryGetValue(estado.Value, out string nombre) ? nombre : null;
        }

        /// <summary>
        /// Pone <c>nombreEstado</c> a cada contacto de la lista (puede mezclar empresas en <c>GET api/Clientes?filtro=</c>): como mucho
        /// una lectura por empresa, y ninguna mientras dure la caché. Nunca lanza.
        /// </summary>
        public static void Rellenar(IEnumerable<ClienteDTO> clientes)
        {
            if (clientes == null)
            {
                return;
            }
            try
            {
                foreach (ClienteDTO cliente in clientes.Where(c => c != null))
                {
                    cliente.nombreEstado = Nombre(cliente.empresa, cliente.estado);
                }
            }
            catch (Exception ex)
            {
                // Ante cualquier sorpresa, la búsqueda sale igual (sin los nombres que falten).
                try
                {
                    registrar?.Invoke(ex);
                }
                catch
                {
                }
            }
        }

        /// <summary>Un solo contacto (ficha, cliente elegido en el selector). Nunca lanza.</summary>
        public static void Rellenar(ClienteDTO cliente)
        {
            if (cliente != null)
            {
                Rellenar(new[] { cliente });
            }
        }

        /// <summary>Startup: lee la tabla con su propio contexto.</summary>
        public static void UsarBaseDeDatos(Action<Exception> registrarError)
        {
            Configurar(empresa =>
            {
                using (var db = new NVEntities())
                {
                    return db.Database.SqlQuery<FilaEstadoCliente>(SQL_NOMBRES, new SqlParameter("@p0", empresa)).ToList();
                }
            }, registrarError);
        }

        internal static void Configurar(Func<string, IEnumerable<FilaEstadoCliente>> nuevoLector, Action<Exception> registrarError = null,
            Func<DateTime> nuevoReloj = null)
        {
            lector = nuevoLector;
            registrar = registrarError;
            reloj = nuevoReloj ?? (() => DateTime.UtcNow);
            cache.Clear();
        }

        /// <summary>Pruebas: sin lector (todos los nombres a null).</summary>
        internal static void Reiniciar() => Configurar(null);
    }
}
