using NestoAPI.Models;
using NestoAPI.Models.PedidosVenta;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>
    /// NestoAPI#925: el tipo de nota de entrega (Entrega/Recogida/Cobro) en las listas de pedidos, con la misma regla que el detalle
    /// (<see cref="TiposNotaEntrega.DeLaNota"/>). Si la nota es o no sale de la consulta de cada lista (CabPedidoVta.NotaEntrega); el tipo,
    /// de UNA lectura de NotasEntregaCabecera por empresa para todas las notas de la lista (nunca una por fila). Los que no son nota no se
    /// preguntan. Si la tabla no existe o la lectura falla, las notas salen como «Entrega» (lo mismo que el detalle sin fila) y a ELMAH.
    /// </summary>
    public static class TipoNotaEntregaListas
    {
        private class FilaTipo
        {
            public int Pedido { get; set; }
            public string Tipo { get; set; }
        }

        /// <summary>
        /// Pone el tipo a cada elemento: null a los que no son nota y, a las notas, el de su fila (sin fila, «Entrega»).
        /// <paramref name="leerTipos"/> recibe las (empresa, pedido) de las notas y devuelve los tipos tal cual están en la tabla; solo se
        /// llama si hay alguna nota, y una sola vez.
        /// </summary>
        internal static void Aplicar<T>(IEnumerable<T> elementos, Func<T, string> empresa, Func<T, int> pedido, Func<T, bool> esNota,
            Action<T, string> ponerTipo, Func<IReadOnlyCollection<(string Empresa, int Pedido)>, IDictionary<(string Empresa, int Pedido), string>> leerTipos)
        {
            List<T> lista = (elementos ?? Enumerable.Empty<T>()).Where(e => e != null).ToList();
            List<(string Empresa, int Pedido)> notas = lista.Where(esNota)
                .Select(e => (Empresa: (empresa(e) ?? string.Empty).Trim(), Pedido: pedido(e)))
                .Distinct()
                .ToList();
            IDictionary<(string Empresa, int Pedido), string> tipos = notas.Count == 0
                ? new Dictionary<(string Empresa, int Pedido), string>()
                : leerTipos(notas) ?? new Dictionary<(string Empresa, int Pedido), string>();
            foreach (T elemento in lista)
            {
                bool nota = esNota(elemento);
                string tipoFila = null;
                if (nota)
                {
                    _ = tipos.TryGetValue(((empresa(elemento) ?? string.Empty).Trim(), pedido(elemento)), out tipoFila);
                }
                ponerTipo(elemento, TiposNotaEntrega.DeLaNota(nota, tipoFila));
            }
        }

        /// <summary><see cref="Aplicar{T}"/> leyendo de la base de datos (una consulta por empresa).</summary>
        public static void Rellenar<T>(NVEntities db, IEnumerable<T> elementos, Func<T, string> empresa, Func<T, int> pedido, Func<T, bool> esNota,
            Action<T, string> ponerTipo)
        {
            Aplicar(elementos, empresa, pedido, esNota, ponerTipo, notas => LeerTipos(db, notas));
        }

        /// <summary>Los tipos de esas notas en NotasEntregaCabecera, tal cual (sin fila, no vienen). Nunca lanza.</summary>
        internal static Dictionary<(string Empresa, int Pedido), string> LeerTipos(NVEntities db, IReadOnlyCollection<(string Empresa, int Pedido)> notas)
        {
            var tipos = new Dictionary<(string Empresa, int Pedido), string>();
            if (db == null || notas == null || notas.Count == 0)
            {
                return tipos;
            }
            try
            {
                if (!ColumnasOpcionales.ExisteTabla(db, RepositorioNotasEntregaCabecera.TABLA))
                {
                    return tipos;
                }
                foreach (IGrouping<string, (string Empresa, int Pedido)> grupo in notas.GroupBy(n => n.Empresa))
                {
                    // Enteros en el texto (sin inyección posible); la empresa, por parámetro.
                    string ids = string.Join(", ", grupo.Select(n => n.Pedido).Distinct().Select(n => n.ToString(CultureInfo.InvariantCulture)));
                    List<FilaTipo> filas = db.Database.SqlQuery<FilaTipo>(
                        $"SELECT Pedido, RTRIM(Tipo) AS Tipo FROM dbo.{RepositorioNotasEntregaCabecera.TABLA} WITH (NOLOCK) WHERE Empresa = @p0 AND Pedido IN ({ids})",
                        grupo.Key).ToList();
                    foreach (FilaTipo fila in filas)
                    {
                        tipos[(grupo.Key, fila.Pedido)] = fila.Tipo;
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Notas de entrega #925] No se ha podido leer el tipo de las notas de una lista de pedidos (salen como «Entrega»): {ex.Message}", ex));
            }
            return tipos;
        }
    }
}
