using NestoAPI.Models.PreparacionAlmacen;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PreparacionAlmacen
{
    /// <summary>
    /// NestoAPI#914 (Carlos 30/11/26: «Arreglarlo para que no vuelva a pasar, pero medir por la noche»): dos PDA en la misma recogida (picking o
    /// reposición) leen las mismas unidades de una parada; la que sube tarde (cola sin red, o la ventana de 1-2 s) no lo sabe y en local cada una
    /// ve la parada completa. Lo resuelto se recorta al montarlo (<see cref="ServicioPreparacionAlmacen.RepartirLoResuelto"/>), así que el exceso
    /// desaparecía en silencio: se habían cogido físicamente unidades de más y nadie avisaba.
    /// <para>LA REGLA (pura): lo leído de más es lo leído NETO del producto por todos (sin faltas: una falta no es mercancía cogida) por encima
    /// de lo que se espera de él en la recogida (la suma de sus paradas, la MISMA fuente que <see cref="ServicioPreparacionAlmacen.MontarRecogida"/>).
    /// Un producto que ya no está en la recogida (esperado 0, p. ej. un pedido sacado del picking, NestoAPI#590) no se juzga.</para>
    /// </summary>
    public static class ReglaLecturaDeMas
    {
        /// <summary>Una lectura de este lote ¿puede pasarse? Positiva, de la fase del recorrido, que no es falta, de un picking o una reposición.</summary>
        public static bool PuedeExceder(EscaneoAlmacenDTO e) =>
            EsDelRecorrido(e) && e.Cantidad > 0 && !EsFalta(e);

        /// <summary>De la fase del recorrido (PICK) de un picking o una reposición: las que cuentan para lo leído de la recogida.</summary>
        public static bool EsDelRecorrido(EscaneoAlmacenDTO e) =>
            e != null
            && string.Equals(e.Fase?.Trim(), CasadorEscaneos.FASE_PICKING, StringComparison.OrdinalIgnoreCase)
            && CasadorEscaneos.NormalizarTipoOrigen(CasadorEscaneos.TipoOrigenDe(e)) != null
            && CasadorEscaneos.NumeroOrigenDe(e) > 0
            && !string.IsNullOrWhiteSpace(e.Producto);

        private static bool EsFalta(EscaneoAlmacenDTO e) =>
            string.Equals(e.Metodo?.Trim(), CasadorEscaneos.METODO_FALTA, StringComparison.OrdinalIgnoreCase);

        private static string Clave(string producto) => producto?.Trim().ToUpperInvariant() ?? string.Empty;

        /// <summary>
        /// Lo que pasa de lo esperado con las lecturas NUEVAS de una recogida (ya guardadas, en el orden en que llegaron), sabiendo lo que había
        /// antes (<paramref name="antes"/>, las lecturas de la recogida tal como estaban justo antes de guardarlas, bajo el cerrojo). Las negativas
        /// del lote (deshacer) también mueven la cuenta; las faltas no. Cada lectura positiva solo puede pasarse en lo suyo.
        /// </summary>
        /// <param name="usuario">Quien sube el lote (se quita de «lo había cogido»).</param>
        public static List<ExcesoEscaneoDTO> Calcular(string tipo, int numero, IEnumerable<LineaPickingAlmacenDTO> recorrido,
            IEnumerable<LecturaPickingAlmacen> antes, IEnumerable<EscaneoAlmacenDTO> nuevas, string usuario)
        {
            var excesos = new List<ExcesoEscaneoDTO>();
            List<LineaPickingAlmacenDTO> paradas = (recorrido ?? Enumerable.Empty<LineaPickingAlmacenDTO>()).Where(p => p != null).ToList();
            Dictionary<string, int> esperado = paradas
                .GroupBy(p => Clave(p.Producto))
                .ToDictionary(g => g.Key, g => g.Sum(p => Math.Max(0, p.Cantidad)));
            List<LecturaPickingAlmacen> previas = (antes ?? Enumerable.Empty<LecturaPickingAlmacen>()).Where(l => l != null).ToList();
            Dictionary<string, int> leido = previas
                .GroupBy(l => Clave(l.Producto))
                .ToDictionary(g => g.Key, g => g.Sum(l => l.Unidades));
            string quienSube = Persona(usuario);
            // Novedades 1719/1720 (18/12/26): en una reposición, lo leído de un producto que ya no está en ella también se avisa (toda la lectura)
            bool juzgarFuera = ReglaLecturaFueraDeReposicion.Aplica(tipo);

            foreach (EscaneoAlmacenDTO e in (nuevas ?? Enumerable.Empty<EscaneoAlmacenDTO>()).Where(EsDelRecorrido).Where(x => !EsFalta(x)))
            {
                string producto = Clave(e.Producto);
                int total = leido.TryGetValue(producto, out int t) ? t : 0;
                leido[producto] = total + e.Cantidad;
                if (e.Cantidad <= 0)
                {
                    continue;
                }
                if (!esperado.TryGetValue(producto, out int espera) || espera <= 0)
                {
                    int fuera = Math.Max(0, total + e.Cantidad) - Math.Max(0, total);
                    if (juzgarFuera && fuera > 0)
                    {
                        excesos.Add(ExcesoFuera(tipo, numero, e, fuera, paradas.Where(p => Clave(p.Producto) == producto)));
                    }
                    continue;
                }
                int sobra = Math.Max(0, total + e.Cantidad - espera) - Math.Max(0, total - espera);
                if (sobra <= 0)
                {
                    continue;
                }
                List<string> cogieron = previas
                    .Where(l => Clave(l.Producto) == producto)
                    .GroupBy(l => Persona(l.Usuario) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Key.Length > 0 && g.Sum(l => l.Unidades) > 0 && !string.Equals(g.Key, quienSube, StringComparison.OrdinalIgnoreCase))
                    .Select(g => g.Key)
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                LineaPickingAlmacenDTO parada = paradas.FirstOrDefault(p => Clave(p.Producto) == producto);
                excesos.Add(new ExcesoEscaneoDTO
                {
                    IdCliente = e.IdCliente,
                    TipoOrigen = tipo,
                    NumeroOrigen = numero,
                    Producto = e.Producto.Trim(),
                    Descripcion = parada?.Descripcion?.Trim(),
                    Unidades = sobra,
                    Hueco = string.IsNullOrWhiteSpace(e.Hueco) ? HuecoDe(paradas.Where(p => Clave(p.Producto) == producto)) : e.Hueco.Trim(),
                    LoHabiaCogido = cogieron.Count == 0 ? null : Nombres(cogieron),
                    Cuando = e.FechaEscaneo
                });
            }
            return excesos;
        }

        /// <summary>
        /// Novedades 1719/1720: el exceso de una lectura de un producto que ya no está en la reposición (sobra toda), con el aviso hecho. Hueco: el
        /// de la lectura o, si no lo trae, el de alguna parada que quede a 0.
        /// </summary>
        private static ExcesoEscaneoDTO ExcesoFuera(string tipo, int numero, EscaneoAlmacenDTO e, int unidades, IEnumerable<LineaPickingAlmacenDTO> suyas)
        {
            List<LineaPickingAlmacenDTO> paradas = suyas.ToList();
            string descripcion = paradas.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.Descripcion))?.Descripcion?.Trim();
            string hueco = string.IsNullOrWhiteSpace(e.Hueco) ? HuecoDe(paradas) : e.Hueco.Trim();
            return new ExcesoEscaneoDTO
            {
                IdCliente = e.IdCliente,
                TipoOrigen = tipo,
                NumeroOrigen = numero,
                Producto = e.Producto.Trim(),
                Descripcion = descripcion,
                Unidades = unidades,
                Hueco = hueco,
                LoHabiaCogido = null,
                Cuando = e.FechaEscaneo,
                FueraDeLaRecogida = true,
                Aviso = ReglaLecturaFueraDeReposicion.AvisoLectura(numero, e.Producto.Trim(), descripcion, unidades, hueco)
            };
        }

        /// <summary>
        /// Lo leído de más de cada producto de la recogida tal como está ahora (para el GET y para Terminar). Solo productos que siguen en la
        /// recogida (esperado &gt; 0). Una lectura negativa posterior («ya las he devuelto») lo baja.
        /// </summary>
        public static List<DeMasRecogidaDTO> DeMas(IEnumerable<LineaPickingAlmacenDTO> recorrido, IEnumerable<LecturaPickingAlmacen> lecturas)
        {
            List<LineaPickingAlmacenDTO> paradas = (recorrido ?? Enumerable.Empty<LineaPickingAlmacenDTO>()).Where(p => p != null).ToList();
            var resultado = new List<DeMasRecogidaDTO>();
            foreach (IGrouping<string, LecturaPickingAlmacen> producto in (lecturas ?? Enumerable.Empty<LecturaPickingAlmacen>())
                .Where(l => l != null).GroupBy(l => Clave(l.Producto)))
            {
                List<LineaPickingAlmacenDTO> suyas = paradas.Where(p => Clave(p.Producto) == producto.Key).ToList();
                int esperado = suyas.Sum(p => Math.Max(0, p.Cantidad));
                int leido = Math.Max(0, producto.Sum(l => l.Unidades));
                if (esperado <= 0 || leido <= esperado)
                {
                    continue;
                }
                resultado.Add(new DeMasRecogidaDTO
                {
                    Producto = suyas[0].Producto?.Trim() ?? producto.First().Producto?.Trim(),
                    Descripcion = suyas[0].Descripcion?.Trim(),
                    Esperado = esperado,
                    Leido = leido,
                    Unidades = leido - esperado,
                    Lectores = producto.GroupBy(l => Persona(l.Usuario) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                        .Where(g => g.Key.Length > 0 && g.Sum(l => l.Unidades) > 0)
                        .Select(g => g.Key).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList(),
                    Hueco = HuecoDe(suyas)
                });
            }
            return resultado.OrderBy(d => d.Producto, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Pone <see cref="LineaRecogidaDTO.DeMas"/> en la última parada de cada producto leído de más (y 0 en las demás).</summary>
        public static void Marcar(List<LineaRecogidaDTO> lineas, IEnumerable<DeMasRecogidaDTO> deMas)
        {
            foreach (LineaRecogidaDTO linea in lineas ?? new List<LineaRecogidaDTO>())
            {
                linea.DeMas = 0;
            }
            foreach (DeMasRecogidaDTO d in deMas ?? Enumerable.Empty<DeMasRecogidaDTO>())
            {
                LineaRecogidaDTO ultima = (lineas ?? new List<LineaRecogidaDTO>()).Where(l => Clave(l.Producto) == Clave(d.Producto))
                    .OrderBy(l => l.Orden).LastOrDefault();
                if (ultima != null)
                {
                    ultima.DeMas = d.Unidades;
                }
            }
        }

        /// <summary>
        /// El aviso de Terminar (no bloquea): «Hay 2 unidades de más de X leídas por dos personas (Pedro y Andre): compruebe que se han devuelto a
        /// su hueco.», una frase por producto. Null si no hay nada de más.
        /// </summary>
        public static string Aviso(IEnumerable<DeMasRecogidaDTO> deMas)
        {
            List<string> frases = (deMas ?? Enumerable.Empty<DeMasRecogidaDTO>()).Where(d => d != null && d.Unidades > 0).Select(Frase).ToList();
            return frases.Count == 0 ? null : string.Join(" ", frases);
        }

        internal static string Frase(DeMasRecogidaDTO d)
        {
            bool una = d.Unidades == 1;
            string que = string.IsNullOrWhiteSpace(d.Descripcion) ? d.Producto : $"{d.Descripcion.Trim()} ({d.Producto})";
            string unidades = una ? "1 unidad" : $"{d.Unidades} unidades";
            string leidas = una ? "leída" : "leídas";
            List<string> lectores = d.Lectores ?? new List<string>();
            string quien;
            if (lectores.Count >= 2)
            {
                quien = $" por {Cuantas(lectores.Count)} personas ({Nombres(lectores)})";
            }
            else if (lectores.Count == 1)
            {
                quien = $" por {lectores[0]}";
            }
            else
            {
                quien = string.Empty;
            }
            string devuelto = una ? "se ha devuelto" : "se han devuelto";
            return $"Hay {unidades} de más de {que} {leidas}{quien}: compruebe que {devuelto} a su hueco.";
        }

        private static string Cuantas(int n)
        {
            switch (n)
            {
                case 2: return "dos";
                case 3: return "tres";
                case 4: return "cuatro";
                default: return n.ToString();
            }
        }

        /// <summary>«Pedro», «Pedro y Andre», «Ana, Pedro y Andre».</summary>
        public static string Nombres(IList<string> nombres)
        {
            if (nombres == null || nombres.Count == 0)
            {
                return null;
            }
            return nombres.Count == 1 ? nombres[0] : string.Join(", ", nombres.Take(nombres.Count - 1)) + " y " + nombres[nombres.Count - 1];
        }

        /// <summary>El hueco de la primera parada que lo tiene, como lo pinta el recorrido («001/002/004»).</summary>
        public static string HuecoDe(IEnumerable<LineaPickingAlmacenDTO> paradas)
        {
            LineaPickingAlmacenDTO p = (paradas ?? Enumerable.Empty<LineaPickingAlmacenDTO>())
                .OrderBy(x => x.Orden)
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Pasillo) || !string.IsNullOrWhiteSpace(x.Fila) || !string.IsNullOrWhiteSpace(x.Columna));
            return p == null ? null : $"{p.Pasillo?.Trim()}/{p.Fila?.Trim()}/{p.Columna?.Trim()}";
        }

        internal static string Persona(string usuario)
        {
            string limpio = UsuarioAuditoriaHelper.SinDominio(usuario);
            return string.IsNullOrWhiteSpace(limpio) ? null : limpio.Trim();
        }
    }

    /// <summary>
    /// NestoAPI#914 (30/11/26): pone en fila las subidas de una misma recogida para mirar lo leído de más sin carreras (dos PDA que suben a la vez).
    /// </summary>
    public interface ICerrojoRecogidas
    {
        /// <summary>
        /// Ejecuta <paramref name="trabajo"/> con el cerrojo de la recogida tomado y en una transacción: si el trabajo termina, se confirma; si
        /// falla (o no se consigue el cerrojo), se deshace todo lo que haya hecho y se lanza la excepción.
        /// </summary>
        Task<T> EnCerrojo<T>(string empresa, string tipo, int numero, Func<Task<T>> trabajo);
    }

    /// <summary>
    /// UN cerrojo de aplicación por recogida (sp_getapplock, dueño la transacción), el mismo patrón que los bultos del packing
    /// (<see cref="RepositorioPreparacionAlmacen.SQL_GUARDAR_BULTO_SIN_PISAR"/>): es lo primero que se pide, así que nunca hay dos bloqueos en
    /// distinto orden. La transacción es la del contexto del servicio, así que la lectura de lo que había y los INSERT del repositorio (el mismo
    /// contexto) van dentro. Si en 5 s no se consigue, se lanza (quien llama guarda igual, sin mirar el exceso).
    /// </summary>
    public class CerrojoRecogidasSql : ICerrojoRecogidas
    {
        internal const int ESPERA_MS = 5000;
        internal const string SQL_CERROJO = @"
DECLARE @cerrojo int;
EXEC @cerrojo = sp_getapplock @Resource = @recurso, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
SELECT @cerrojo;";

        private readonly Database baseDeDatos;

        public CerrojoRecogidasSql(Database baseDeDatos)
        {
            this.baseDeDatos = baseDeDatos;
        }

        /// <summary>«PreparacionEscaneos:1:PICK:99633».</summary>
        public static string Recurso(string empresa, string tipo, int numero) =>
            $"PreparacionEscaneos:{empresa?.Trim()}:{tipo?.Trim().ToUpperInvariant()}:{numero}";

        public async Task<T> EnCerrojo<T>(string empresa, string tipo, int numero, Func<Task<T>> trabajo)
        {
            using (DbContextTransaction tx = baseDeDatos.BeginTransaction())
            {
                int cerrojo = await baseDeDatos.SqlQuery<int>(SQL_CERROJO, new SqlParameter("@recurso", Recurso(empresa, tipo, numero)))
                    .FirstAsync().ConfigureAwait(false);
                if (cerrojo < 0)
                {
                    throw new TimeoutException($"No se ha conseguido el cerrojo de {tipo} {numero} (sp_getapplock {cerrojo}).");
                }
                T resultado = await trabajo().ConfigureAwait(false);
                tx.Commit();
                return resultado;
            }
        }
    }
}
