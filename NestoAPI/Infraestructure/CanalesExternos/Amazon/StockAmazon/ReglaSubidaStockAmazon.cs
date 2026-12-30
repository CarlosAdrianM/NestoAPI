using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon
{
    // NestoAPI#917 corte 3 (Carlos 30/12/26, con el visto bueno de Enrique al cálculo): la subida REAL de la cantidad a Amazon para una lista
    // corta de SKU. Nace APAGADA. LO PURO aquí: parámetros, qué se sube, por qué no lo demás, los frenos y la comprobación del día siguiente.

    public enum ModoSubidaStockAmazon
    {
        /// <summary>No hace nada. También sin fila o con cualquier valor que no se entienda.</summary>
        Apagado,
        /// <summary>Calcula, pregunta a Amazon si lo aceptaría (VALIDATION_PREVIEW) y lo apunta. No cambia nada en Amazon.</summary>
        Ensayo,
        /// <summary>Sube de verdad.</summary>
        Encendido
    }

    /// <summary>Lo que dice ParametrosUsuario, empresa 1, «(defecto)». Un valor que falta o no se entiende: el de por defecto, el más prudente.</summary>
    public class ParametrosSubidaStockAmazon
    {
        public const string CLAVE = "CanalesExternos.Amazon.StockSubida";
        public const string CLAVE_SKUS = CLAVE + ".Skus";
        public const string CLAVE_TOPE = CLAVE + ".TopePorSku";
        public const string CLAVE_MAXIMO = CLAVE + ".MaxPorPasada";
        public const string CLAVE_PORCENTAJE = CLAVE + ".PctACero";
        public const string CLAVE_HORAS = CLAVE + ".HorasInforme";

        public const int TOPE_DEFECTO = 999;
        public const int MAXIMO_DEFECTO = 25;
        public const int PORCENTAJE_DEFECTO = 50;
        public const int HORAS_DEFECTO = 6;

        public ModoSubidaStockAmazon Modo { get; set; }
        public List<string> Skus { get; set; } = new List<string>();
        /// <summary>Nunca se enseña en Amazon más de esta cantidad.</summary>
        public int TopePorSku { get; set; } = TOPE_DEFECTO;
        public int MaximoPorPasada { get; set; } = MAXIMO_DEFECTO;
        /// <summary>Si bajan a 0 de golpe más de este porcentaje (y al menos <see cref="ReglaSubidaStockAmazon.MINIMO_A_CERO"/>), no se sube nada.</summary>
        public int PorcentajeACero { get; set; } = PORCENTAJE_DEFECTO;
        public int HorasInforme { get; set; } = HORAS_DEFECTO;

        public static ParametrosSubidaStockAmazon Leer(ILectorParametrosUsuario lector)
        {
            string Valor(string clave) => lector.LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, clave);
            var p = new ParametrosSubidaStockAmazon { Modo = LeerModo(Valor(CLAVE)) };
            p.Skus = LeerSkus(Valor(CLAVE_SKUS));
            p.TopePorSku = Entero(Valor(CLAVE_TOPE), 1, 9999, TOPE_DEFECTO);
            p.MaximoPorPasada = Entero(Valor(CLAVE_MAXIMO), 0, 500, MAXIMO_DEFECTO);
            p.PorcentajeACero = Entero(Valor(CLAVE_PORCENTAJE), 0, 100, PORCENTAJE_DEFECTO);
            p.HorasInforme = Entero(Valor(CLAVE_HORAS), 1, 24, HORAS_DEFECTO);
            return p;
        }

        /// <summary>Solo las palabras exactas (sin mirar mayúsculas): «1», «sí» o una errata son Apagado.</summary>
        public static ModoSubidaStockAmazon LeerModo(string valor)
        {
            string limpio = valor?.Trim() ?? string.Empty;
            return string.Equals(limpio, nameof(ModoSubidaStockAmazon.Encendido), StringComparison.OrdinalIgnoreCase) ? ModoSubidaStockAmazon.Encendido
                : string.Equals(limpio, nameof(ModoSubidaStockAmazon.Ensayo), StringComparison.OrdinalIgnoreCase) ? ModoSubidaStockAmazon.Ensayo
                : ModoSubidaStockAmazon.Apagado;
        }

        /// <summary>Los SKU, separados por coma o punto y coma, sin repetir y en su orden.</summary>
        public static List<string> LeerSkus(string valor)
            => (valor ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        private static int Entero(string valor, int minimo, int maximo, int defecto)
            => int.TryParse(valor?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= minimo && n <= maximo ? n : defecto;
    }

    public enum ResultadoSubidaStockAmazon
    {
        /// <summary>Amazon la ha aceptado (en ensayo: la aceptaría).</summary>
        Aceptada,
        /// <summary>Amazon ha dicho que no es válida: no ha cambiado nada.</summary>
        Rechazada,
        /// <summary>No se ha podido hacer, o no consta la respuesta de Amazon.</summary>
        Error,
        /// <summary>No se ha intentado, por el motivo que dice.</summary>
        NoSubida
    }

    /// <summary>Un SKU de la lista: lo que se subiría (o se ha subido), o por qué no.</summary>
    public class FilaSubidaStockAmazon
    {
        public string Sku { get; set; }
        public string Producto { get; set; }
        public string Nombre { get; set; }
        /// <summary>Lo que tiene Amazon según el informe de la pasada.</summary>
        public int? CantidadAntes { get; set; }
        /// <summary>Lo que se sube (con el tope aplicado). Null si no se sabe.</summary>
        public int? Cantidad { get; set; }
        /// <summary>true = pasa todas las reglas.</summary>
        public bool Subir { get; set; }
        /// <summary>El listado está inactivo y a 0 en Amazon, y hay unidades: se sube para que vuelva a estar activo.</summary>
        public bool Reactiva { get; set; }
        public string Resultado { get; set; } = nameof(ResultadoSubidaStockAmazon.NoSubida);
        public string Motivo { get; set; }
        /// <summary>Lo que ha dicho Amazon (avisos y errores), recortado.</summary>
        public string Respuesta { get; set; }
        public string SubmissionId { get; set; }
    }

    public class PlanSubidaStockAmazon
    {
        /// <summary>Con texto: en esta pasada no se sube NADA, y por qué.</summary>
        public string MotivoGeneral { get; set; }
        public List<FilaSubidaStockAmazon> Filas { get; set; } = new List<FilaSubidaStockAmazon>();
    }

    /// <summary>Una subida de verdad que Amazon aceptó y todavía no se ha comprobado.</summary>
    public class SubidaPorVerificarStockAmazon
    {
        public int Id { get; set; }
        public string Sku { get; set; }
        public string Producto { get; set; }
        public DateTime Fecha { get; set; }
        public int CantidadSubida { get; set; }
        /// <summary>Se subió para reactivar un listado que estaba inactivo a 0.</summary>
        public bool Reactiva { get; set; }
    }

    public enum VerificacionSubidaStockAmazon
    {
        /// <summary>Amazon tiene lo que se subió.</summary>
        Aplicada,
        /// <summary>Amazon no lo tiene, y nuestro cálculo sigue siendo el mismo.</summary>
        NoAplicada,
        /// <summary>No se puede saber: nuestro cálculo ha cambiado, hay otra subida posterior o el SKU ya no está en el informe.</summary>
        SinComparar
    }

    public class ComprobacionSubidaStockAmazon
    {
        public SubidaPorVerificarStockAmazon Subida { get; set; }
        public VerificacionSubidaStockAmazon Verificacion { get; set; }
        public string Nombre { get; set; }
        public int? CantidadAmazon { get; set; }
        /// <summary>Solo en una reactivación que no ha servido: qué hay que mirar.</summary>
        public string Motivo { get; set; }
    }

    /// <summary>
    /// NestoAPI#917 corte 3: LAS REGLAS (puras) de la subida. No calculan stock: la cantidad es la <c>CantidadCalculada</c> de la sombra. Ante la
    /// duda NO se sube: subir un 0 a un listado que no se ha sabido leer lo deja sin vender.
    /// </summary>
    public static class ReglaSubidaStockAmazon
    {
        /// <summary>Con menos bajadas a 0 que estas no hay freno, sea cual sea el porcentaje.</summary>
        public const int MINIMO_A_CERO = 3;
        public const string LISTADO_ACTIVO = "Active";
        public const string LISTADO_INACTIVO = "Inactive";
        public const string NOTA_REACTIVAR = "Estaba inactivo a 0: se sube para reactivarlo.";

        public const string MOTIVO_SIN_CALCULO = "No hay cálculo del stock de esta pasada: no se sube nada.";
        public const string MOTIVO_LISTA_VACIA = "No hay ningún SKU en la lista de la subida automática.";
        public const string MOTIVO_NO_ESTA = "El SKU no está en el informe de listados de Amazon.es.";
        public const string MOTIVO_AMBIGUO = "Hay varios listados con ese SKU que solo se diferencian en las mayúsculas: escríbalo en la lista exactamente como está en Amazon.";
        public const string MOTIVO_FBA = "Es de FBA (lo envía Amazon): no se toca nunca.";
        public const string MOTIVO_NO_EXISTE = "El producto no existe en Nesto: no se toca lo que hay en Amazon.";
        public const string MOTIVO_NO_RECONOCIDO = "No se sabe de qué producto de Nesto es este SKU: no se toca lo que hay en Amazon.";

        private static readonly HashSet<string> TIPOS_QUE_SE_SUBEN = new HashSet<string>(StringComparer.Ordinal)
        {
            nameof(TipoSkuAmazon.Base), nameof(TipoSkuAmazon.Duplicado), nameof(TipoSkuAmazon.Pack), nameof(TipoSkuAmazon.Lote)
        };

        private static readonly HashSet<string> ORIGENES_QUE_SE_SUBEN = new HashSet<string>(StringComparer.Ordinal)
        {
            nameof(OrigenStockAmazon.Algete), nameof(OrigenStockAmazon.Tiendas), nameof(OrigenStockAmazon.SinStock), nameof(OrigenStockAmazon.NoVendible)
        };

        public static PlanSubidaStockAmazon Planificar(ResultadoStockAmazonSombra sombra, ParametrosSubidaStockAmazon parametros, DateTime ahoraUtc)
        {
            var plan = new PlanSubidaStockAmazon();
            List<string> lista = parametros.Skus;
            if (lista.Count == 0)
            {
                plan.MotivoGeneral = MOTIVO_LISTA_VACIA;
                return plan;
            }
            if (sombra?.Todos == null || sombra.Todos.Count == 0)
            {
                plan.MotivoGeneral = MOTIVO_SIN_CALCULO;
                plan.Filas = lista.Select(s => new FilaSubidaStockAmazon { Sku = s, Motivo = MOTIVO_SIN_CALCULO }).ToList();
                return plan;
            }

            ILookup<string, DiferenciaStockAmazonDTO> porSku = sombra.Todos.ToLookup(d => d.Sku?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase);
            var calculables = new List<FilaSubidaStockAmazon>();
            foreach (string sku in lista)
            {
                (DiferenciaStockAmazonDTO listado, string motivo) = Buscar(porSku[sku].ToList(), sku);
                motivo = motivo ?? MotivoPorElQueNoSeToca(listado);
                var fila = new FilaSubidaStockAmazon
                {
                    Sku = listado?.Sku ?? sku,
                    Producto = listado?.Producto,
                    Nombre = listado?.Nombre,
                    CantidadAntes = listado?.CantidadAmazon,
                    Motivo = motivo
                };
                if (motivo == null)
                {
                    fila.Cantidad = Limitar(listado.CantidadCalculada.Value, parametros.TopePorSku);
                    fila.Subir = fila.Cantidad != (fila.CantidadAntes ?? 0);
                    fila.Reactiva = fila.Subir && EstaInactivoACeroConStock(listado);
                    fila.Motivo = fila.Reactiva ? NOTA_REACTIVAR : fila.Subir ? null : "No hace falta: Amazon ya tiene esa cantidad.";
                    calculables.Add(fila);
                }
                plan.Filas.Add(fila);
            }

            plan.MotivoGeneral = MotivoInforme(sombra.FechaInformeAmazonUtc, parametros.HorasInforme, ahoraUtc)
                ?? MotivoFrenoACero(calculables, parametros.PorcentajeACero);
            if (plan.MotivoGeneral != null)
            {
                NoSubir(plan.Filas.Where(f => f.Subir), plan.MotivoGeneral);
                return plan;
            }
            NoSubir(plan.Filas.Where(f => f.Subir).Skip(parametros.MaximoPorPasada).ToList(),
                $"Se ha llegado al máximo de {parametros.MaximoPorPasada} SKU por pasada: queda para la siguiente.");
            return plan;
        }

        private static (DiferenciaStockAmazonDTO, string) Buscar(List<DiferenciaStockAmazonDTO> encontrados, string sku)
        {
            if (encontrados.Count == 0)
            {
                return (null, MOTIVO_NO_ESTA);
            }
            if (encontrados.Count == 1)
            {
                return (encontrados[0], null);
            }
            List<DiferenciaStockAmazonDTO> exactos = encontrados.Where(e => string.Equals(e.Sku?.Trim(), sku, StringComparison.Ordinal)).ToList();
            return exactos.Count == 1 ? (exactos[0], (string)null) : (null, MOTIVO_AMBIGUO);
        }

        /// <summary>Las reglas de cada SKU por sí solo; null si se puede subir. Se comprueba lo que SÍ vale, no lo que no: un valor nuevo no se sube.</summary>
        internal static string MotivoPorElQueNoSeToca(DiferenciaStockAmazonDTO d)
        {
            if (d.Tipo == nameof(TipoSkuAmazon.Fba))
            {
                return MOTIVO_FBA;
            }
            if (d.Origen == nameof(OrigenStockAmazon.ProductoNoExiste) || d.Motivo == nameof(MotivoDiferenciaStockAmazon.ProductoNoExiste))
            {
                return MOTIVO_NO_EXISTE;
            }
            if (!TIPOS_QUE_SE_SUBEN.Contains(d.Tipo ?? string.Empty) || !ORIGENES_QUE_SE_SUBEN.Contains(d.Origen ?? string.Empty)
                || d.CantidadCalculada == null || string.IsNullOrWhiteSpace(d.Producto) || d.Motivo == nameof(MotivoDiferenciaStockAmazon.SkuNoReconocido))
            {
                return MOTIVO_NO_RECONOCIDO;
            }
            if (EstaActivo(d) || EstaInactivoACeroConStock(d))
            {
                return null;
            }
            string estado = string.IsNullOrWhiteSpace(d.EstadoListado) ? "sin estado" : d.EstadoListado.Trim();
            string causa = !EsEstado(d, LISTADO_INACTIVO) ? string.Empty
                : d.CantidadAmazon == null ? " y el informe no dice qué cantidad tiene: mírelo en Seller Central"
                : d.CantidadAmazon != 0 ? $" y allí tiene {d.CantidadAmazon}: no es por falta de unidades, mírelo en Seller Central"
                : " y no hay unidades para vender";
            return $"El listado no está activo en Amazon ({estado}){causa}.";
        }

        private static bool EsEstado(DiferenciaStockAmazonDTO d, string estado) => string.Equals(d.EstadoListado?.Trim(), estado, StringComparison.OrdinalIgnoreCase);

        private static bool EstaActivo(DiferenciaStockAmazonDTO d) => EsEstado(d, LISTADO_ACTIVO);

        /// <summary>
        /// Amazon da por inactivo un listado precisamente por estar a 0: si no se subiera, no volvería nunca solo (30/12/26). Solo «Inactive» y con un 0
        /// que conste en el informe; con otra cantidad, u otro estado («Incomplete»), la causa es otra.
        /// </summary>
        private static bool EstaInactivoACeroConStock(DiferenciaStockAmazonDTO d)
            => EsEstado(d, LISTADO_INACTIVO) && d.CantidadAmazon == 0 && d.CantidadCalculada > 0;

        internal static int Limitar(int cantidad, int tope) => Math.Min(Math.Max(0, cantidad), tope);

        private static string MotivoInforme(DateTime? fecha, int horas, DateTime ahoraUtc)
        {
            if (fecha == null)
            {
                return "No se sabe de cuándo es el informe de Amazon: no se sube nada.";
            }
            double antiguedad = (ahoraUtc - Utc(fecha.Value)).TotalHours;
            return antiguedad > horas
                ? $"El informe de Amazon tiene más de {horas} horas: no se sube nada para no comparar con datos viejos."
                : null;
        }

        /// <summary>La fecha del JSON de Amazon llega como Local si trae desfase («+00:00») y como Utc si trae «Z».</summary>
        internal static DateTime Utc(DateTime fecha) => fecha.Kind == DateTimeKind.Local ? fecha.ToUniversalTime() : DateTime.SpecifyKind(fecha, DateTimeKind.Utc);

        /// <summary>Sobre los SKU que se saben calcular, no sobre toda la lista: así los que nunca se suben no esconden una caída.</summary>
        private static string MotivoFrenoACero(List<FilaSubidaStockAmazon> calculables, int porcentaje)
        {
            int aCero = calculables.Count(f => f.Subir && f.Cantidad == 0);
            return aCero >= MINIMO_A_CERO && aCero * 100 > porcentaje * calculables.Count
                ? $"Bajarían a 0 de golpe {aCero} de {calculables.Count} SKU: parece un fallo al leer el stock, así que no se sube nada. Compruebe el stock de esos productos en Nesto."
                : null;
        }

        private static void NoSubir(IEnumerable<FilaSubidaStockAmazon> filas, string motivo)
        {
            foreach (FilaSubidaStockAmazon fila in filas.ToList())
            {
                fila.Subir = false;
                fila.Motivo = motivo;
            }
        }

        /// <summary>
        /// ¿Se aplicó lo que Amazon aceptó? Solo con un informe POSTERIOR a la subida (si no, no sale en el resultado y se queda por comprobar). De
        /// varias subidas del mismo SKU solo cuenta la última.
        /// </summary>
        public static List<ComprobacionSubidaStockAmazon> Verificar(IEnumerable<SubidaPorVerificarStockAmazon> pendientes, ResultadoStockAmazonSombra sombra, int tope)
        {
            var resultado = new List<ComprobacionSubidaStockAmazon>();
            if (sombra?.FechaInformeAmazonUtc == null || sombra.Todos == null || sombra.Todos.Count == 0)
            {
                return resultado;
            }
            DateTime informe = Utc(sombra.FechaInformeAmazonUtc.Value);
            foreach (IGrouping<string, SubidaPorVerificarStockAmazon> grupo in pendientes.GroupBy(p => p.Sku?.Trim() ?? string.Empty, StringComparer.Ordinal))
            {
                List<SubidaPorVerificarStockAmazon> subidas = grupo.OrderByDescending(p => p.Fecha).ThenByDescending(p => p.Id).ToList();
                resultado.AddRange(subidas.Skip(1).Select(s => new ComprobacionSubidaStockAmazon { Subida = s, Verificacion = VerificacionSubidaStockAmazon.SinComparar }));
                SubidaPorVerificarStockAmazon ultima = subidas[0];
                // La fecha del rastro es la del servidor (hora de Madrid)
                if (informe <= DateTime.SpecifyKind(ultima.Fecha, DateTimeKind.Local).ToUniversalTime())
                {
                    continue;
                }
                DiferenciaStockAmazonDTO listado = sombra.Todos.FirstOrDefault(d => string.Equals(d.Sku?.Trim(), grupo.Key, StringComparison.Ordinal));
                var c = new ComprobacionSubidaStockAmazon { Subida = ultima, Nombre = listado?.Nombre, CantidadAmazon = listado?.CantidadAmazon };
                c.Verificacion = listado == null || listado.CantidadCalculada == null ? VerificacionSubidaStockAmazon.SinComparar
                    : (listado.CantidadAmazon ?? 0) == ultima.CantidadSubida ? VerificacionSubidaStockAmazon.Aplicada
                    : Limitar(listado.CantidadCalculada.Value, tope) != ultima.CantidadSubida ? VerificacionSubidaStockAmazon.SinComparar
                    : VerificacionSubidaStockAmazon.NoAplicada;
                if (ultima.Reactiva && SigueSinReactivarse(listado))
                {
                    c.Verificacion = VerificacionSubidaStockAmazon.NoAplicada;
                    c.Motivo = $"Se subió a {ultima.CantidadSubida} para reactivarlo y Amazon lo tiene en estado «{listado.EstadoListado?.Trim()}» y con {listado.CantidadAmazon ?? 0}: " +
                        "el listado puede estar inactivo por otra causa. Mírelo en Seller Central.";
                }
                resultado.Add(c);
            }
            return resultado;
        }

        /// <summary>Sigue inactivo o a 0. Si ya no queda stock, que esté a 0 es lo normal: se ha podido vender todo.</summary>
        private static bool SigueSinReactivarse(DiferenciaStockAmazonDTO d)
            => d?.CantidadCalculada != null
                && ((d.CantidadAmazon ?? 0) <= 0 ? d.CantidadCalculada > 0 : !EstaActivo(d));
    }
}
