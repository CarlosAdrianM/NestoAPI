using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Inmovilizados;
using NestoAPI.Models;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Aparatos
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#913 (Carlos 30/12/26): PASAR UN PRODUCTO A INMOVILIZADO eligiendo el número de serie. Hasta hoy solo lo hacía Nesto viejo
    // (prdPasarProductoAInmovilizado) y la referencia y la serie se tecleaban después en la ficha: así acabaron los inmovilizados 1822 y
    // 1828 con la misma serie. Se usa el MISMO procedimiento y, en la misma transacción, se rellenan el aparato y el enlace con Alquileres.
    // ------------------------------------------------------------------------------------------------------------------

    public class CodigosAltaInmovilizado
    {
        public const string DATOS_INCOMPLETOS = "ALTA_INMOVILIZADO_DATOS_INCOMPLETOS";
        public const string PRODUCTO_NO_EXISTE = "ALTA_INMOVILIZADO_PRODUCTO_NO_EXISTE";
        public const string SERIE_EN_OTRO = "SERIE_EN_OTRO_INMOVILIZADO";
        public const string SERIE_NO_EN_STOCK = "SERIE_NO_EN_STOCK";
        /// <summary>El único que se puede confirmar (ConfirmarSerieNoConocida).</summary>
        public const string SERIE_NO_CONOCIDA = "SERIE_NO_CONOCIDA";
        public const string SIN_STOCK = "SIN_STOCK_EN_EL_ALMACEN";
        public const string HUECO_SIN_ELEGIR = "HUECO_SIN_ELEGIR";
        public const string REGISTRO_NO_ENLAZABLE = "REGISTRO_NO_ENLAZABLE";
        public const string SIN_PRECIO_MEDIO = "PRODUCTO_SIN_PRECIO_MEDIO";
        public const string SIN_SCRIPT = "ALTA_INMOVILIZADO_SIN_SCRIPT";
        public const string OCUPADO = "ALTA_INMOVILIZADO_OCUPADA";
        public const string FALLO = "ALTA_INMOVILIZADO_FALLIDA";
    }

    // ---------------------------------------------------------------- lo leído

    public class GrupoInmovilizadoDTO
    {
        public string Numero { get; set; }
        public string Descripcion { get; set; }
        /// <summary>GruposInmovilizado.NºCuotas: en cuántos meses se amortiza.</summary>
        public int? Meses { get; set; }
        public string CuentaInmovilizado { get; set; }
        public bool Propuesto { get; set; }
        [JsonIgnore] public bool TieneCoeficiente { get; set; }
    }

    public class CodigoAltaInmovilizadoDTO
    {
        public string Codigo { get; set; }
        public string Descripcion { get; set; }
    }

    public class CentroCosteAltaInmovilizadoDTO : CodigoAltaInmovilizadoDTO
    {
        /// <summary>El de su ficha: el que lleva el asiento si no se indica otro.</summary>
        public string Departamento { get; set; }
    }

    public class DepartamentoAltaInmovilizadoDTO : CodigoAltaInmovilizadoDTO
    {
        /// <summary>Cada departamento es de una delegación.</summary>
        public string Delegacion { get; set; }
    }

    public class StockAltaFila
    {
        public string Empresa { get; set; }
        public string Almacen { get; set; }
        public int Cantidad { get; set; }
    }

    public class AlmacenAltaFila
    {
        public string Almacen { get; set; }
        public bool ConUbicaciones { get; set; }
    }

    public class HuecoAltaDTO
    {
        [JsonIgnore] public string Almacen { get; set; }
        public string Pasillo { get; set; }
        public string Fila { get; set; }
        public string Columna { get; set; }
        public int Cantidad { get; set; }
        public string Texto => $"{Pasillo}-{Fila}-{Columna}";
    }

    /// <summary>Lo que no está en <see cref="DatosAparatos"/>: grupos, centros de coste, delegaciones, stock y huecos, y si el procedimiento está preparado.</summary>
    public class DatosAltaInmovilizado
    {
        public List<GrupoInmovilizadoDTO> Grupos { get; set; } = new List<GrupoInmovilizadoDTO>();
        public List<CentroCosteAltaInmovilizadoDTO> CentrosCoste { get; set; } = new List<CentroCosteAltaInmovilizadoDTO>();
        public List<CodigoAltaInmovilizadoDTO> Delegaciones { get; set; } = new List<CodigoAltaInmovilizadoDTO>();
        public List<AlmacenAltaFila> Almacenes { get; set; } = new List<AlmacenAltaFila>();
        /// <summary>ExtractoProducto por empresa (1 y 3) y almacén.</summary>
        public List<StockAltaFila> Stock { get; set; } = new List<StockAltaFila>();
        /// <summary>Ubicaciones de la empresa 1 con cantidad (estados 0 a 2, los que mira el procedimiento).</summary>
        public List<HuecoAltaDTO> Huecos { get; set; } = new List<HuecoAltaDTO>();
        /// <summary>Por lo que entra en el inmovilizado (Productos.PrecioMedio de la empresa 1).</summary>
        public decimal? PrecioMedio { get; set; }
        /// <summary>Scripts/Issue913c lanzado (@Grupo y @UsuarioApi).</summary>
        public bool ProcedimientoPreparado { get; set; }
        /// <summary>Scripts/Issue913d lanzado: el asiento y el extracto llevan la delegación, el centro de coste y el departamento que se le digan.</summary>
        public bool ProcedimientoConImputacion { get; set; }
        public List<DepartamentoAltaInmovilizadoDTO> Departamentos { get; set; } = new List<DepartamentoAltaInmovilizadoDTO>();
    }

    // ---------------------------------------------------------------- lo que se devuelve

    public class StockAltaInmovilizadoDTO
    {
        public string Almacen { get; set; }
        /// <summary>Empresas 1 y 3.</summary>
        public int Cantidad { get; set; }
        /// <summary>Solo la 1: el inmovilizado se da de baja de ella.</summary>
        public int CantidadEmpresa1 { get; set; }
        public bool ConUbicaciones { get; set; }
        public List<HuecoAltaDTO> Huecos { get; set; } = new List<HuecoAltaDTO>();
    }

    public class SerieCandidataDTO
    {
        public string NumeroSerie { get; set; }
        /// <summary>La frase de la historia («En stock: comprado al proveedor…»).</summary>
        public string Situacion { get; set; }
        /// <summary>Dónde entró (la última compra o devolución); null si no se sabe. Puede haber cambiado de almacén después.</summary>
        public string AlmacenEntrada { get; set; }
        public DateTime? FechaEntrada { get; set; }
        public string Documento { get; set; }
        /// <summary>El registro de Alquileres con esta serie que se enlazaría; null si no hay o hay varios.</summary>
        public int? Registro { get; set; }
        public string Cliente { get; set; }
        public string NombreCliente { get; set; }
        /// <summary>Algo que mirar antes de elegirla; null si nada.</summary>
        public string Aviso { get; set; }
    }

    public class CandidatosInmovilizadoDTO
    {
        public string Producto { get; set; }
        public string Nombre { get; set; }
        /// <summary>El único con stock; null si hay varios (lo elige la persona) o ninguno.</summary>
        public string AlmacenPropuesto { get; set; }
        public List<StockAltaInmovilizadoDTO> Stock { get; set; } = new List<StockAltaInmovilizadoDTO>();
        public List<SerieCandidataDTO> Series { get; set; } = new List<SerieCandidataDTO>();
        public List<string> Avisos { get; set; } = new List<string>();
    }

    public class GruposAltaInmovilizadoDTO
    {
        public List<GrupoInmovilizadoDTO> Grupos { get; set; } = new List<GrupoInmovilizadoDTO>();
        public string GrupoPropuesto { get; set; }
        /// <summary>Por qué se propone ese.</summary>
        public string Motivo { get; set; }
        /// <summary>«CA», si existe en la lista.</summary>
        public string CentroCostePropuesto { get; set; }
        /// <summary>El del centro de coste propuesto («ADM» con «CA»). Al asiento solo llega con Scripts/Issue913d lanzado: el ensayo lo avisa.</summary>
        public string DepartamentoPropuesto { get; set; }
        public List<DepartamentoAltaInmovilizadoDTO> Departamentos { get; set; } = new List<DepartamentoAltaInmovilizadoDTO>();
        public List<CentroCosteAltaInmovilizadoDTO> CentrosCoste { get; set; } = new List<CentroCosteAltaInmovilizadoDTO>();
        public List<CodigoAltaInmovilizadoDTO> Delegaciones { get; set; } = new List<CodigoAltaInmovilizadoDTO>();
    }

    public class PeticionAltaInmovilizadoDTO
    {
        public string Producto { get; set; }
        public string NumeroSerie { get; set; }
        public string Almacen { get; set; }
        /// <summary>Sin él, el propuesto para <see cref="Meses"/>.</summary>
        public string Grupo { get; set; }
        /// <summary>Los meses del alquiler (12, 24); sin ellos, herramientas.</summary>
        public int? Meses { get; set; }
        /// <summary>Sin ella, la del almacén.</summary>
        public string Delegacion { get; set; }
        /// <summary>Sin él, <see cref="ReglaAltaInmovilizado.CENTRO_COSTE"/>.</summary>
        public string CentroCoste { get; set; }
        /// <summary>Del extracto y del asiento (la ficha no lo tiene). Sin él, el del centro de coste.</summary>
        public string Departamento { get; set; }
        /// <summary>El hueco, en los almacenes con ubicaciones. Sin él, el único que haya.</summary>
        public string Pasillo { get; set; }
        public string Fila { get; set; }
        public string Columna { get; set; }
        /// <summary>El registro de Alquileres. Sin él, el único con esa serie.</summary>
        public int? Registro { get; set; }
        /// <summary>Se sabe que la serie no consta en ningún sitio y se ha mirado en el aparato.</summary>
        public bool ConfirmarSerieNoConocida { get; set; }
    }

    public class ResultadoAltaInmovilizadoDTO
    {
        public bool Ensayo { get; set; }
        /// <summary>False en el ensayo si falta el script: se puede ver, pero no crear.</summary>
        public bool SePuedeCrear { get; set; }
        /// <summary>El número creado («1829»); null en el ensayo (lo da el procedimiento).</summary>
        public string Inmovilizado { get; set; }
        public string Codigo { get; set; }
        public string Producto { get; set; }
        public string Nombre { get; set; }
        public string NumeroSerie { get; set; }
        public bool SerieConocida { get; set; }
        public string Descripcion { get; set; }
        public string Grupo { get; set; }
        public string NombreGrupo { get; set; }
        public int? Meses { get; set; }
        public string CuentaInmovilizado { get; set; }
        public decimal Importe { get; set; }
        public string Almacen { get; set; }
        public string Hueco { get; set; }
        /// <summary>Stock del almacén (empresas 1 y 3) antes y después.</summary>
        public int StockAntes { get; set; }
        public int StockDespues { get; set; }
        public string Delegacion { get; set; }
        public string CentroCoste { get; set; }
        /// <summary>Null sin Scripts/Issue913d o si la delegación no lo tiene.</summary>
        public string Departamento { get; set; }
        /// <summary>El asiento y el extracto llevan esta delegación, centro de coste y departamento; false, la delegación de quien lo crea y nada más.</summary>
        public bool ImputaElAsiento { get; set; }
        public int? Registro { get; set; }
        /// <summary>Lo que se hace, paso a paso y de usted, para enseñarlo antes de confirmar.</summary>
        public List<string> Pasos { get; set; } = new List<string>();
        public List<string> Avisos { get; set; } = new List<string>();

        [JsonIgnore] internal HuecoAltaDTO HuecoElegido { get; set; }
    }

    // ---------------------------------------------------------------- reglas puras

    /// <summary>
    /// NestoAPI#913: las series que NOMBRA una ficha de inmovilizado, por la columna y por el texto (las dos: si no coinciden, la ficha
    /// está mal y también interesa), y si dos series leídas son la misma (la entera de una con la entera o el primer tramo de la otra;
    /// nunca los dos primeros tramos, que «SHE 001» y «SHE 002» empiezan igual).
    /// </summary>
    public static class ReglaSeriesDeFicha
    {
        public static List<SerieLeidaInmovilizado> Series(InmovilizadoAparatoFila ficha)
        {
            var series = new List<SerieLeidaInmovilizado>();
            SerieLeidaInmovilizado columna = ReglaSerieInmovilizado.DeFicha(ficha);
            if (columna != null)
            {
                series.Add(columna);
            }
            SerieLeidaInmovilizado texto = ReglaSerieInmovilizado.Leer(ficha?.Descripcion);
            if (texto != null && !series.Any(s => ReglaSituacionAparato.MismaSerie(s.Serie, texto.Serie)))
            {
                series.Add(texto);
            }
            return series;
        }

        public static bool EsLaMisma(SerieLeidaInmovilizado a, SerieLeidaInmovilizado b)
            => ReglaSituacionAparato.MismaSerie(a.Serie, b.Serie) || ReglaSituacionAparato.MismaSerie(a.Serie, b.PrimerTramo)
                || ReglaSituacionAparato.MismaSerie(a.PrimerTramo, b.Serie);

        public static bool Nombra(InmovilizadoAparatoFila ficha, string numeroSerie)
        {
            var buscada = new SerieLeidaInmovilizado { Serie = numeroSerie?.Trim(), PrimerTramo = numeroSerie?.Trim() };
            return Series(ficha).Any(s => EsLaMisma(s, buscada));
        }

        /// <summary>El producto de la ficha: la columna o, si no, la «ref.» del texto; null si no lo dice.</summary>
        public static string Producto(InmovilizadoAparatoFila ficha)
        {
            string producto = !string.IsNullOrWhiteSpace(ficha?.Producto) ? ficha.Producto : ReglaDescripcionEtiquetaInmovilizado.ReferenciaEscrita(ficha?.Descripcion);
            return string.IsNullOrWhiteSpace(producto) ? null : producto.Trim();
        }
    }

    /// <summary>
    /// NestoAPI#913: la descripción de la ficha, «{nombre} ref.{producto} n/s {serie}», en los 50 caracteres de la columna. Lo que se
    /// recorta es el nombre: nunca la serie ni la referencia. Si ni así cabe, se quita la referencia (va en su columna).
    /// </summary>
    public static class ReglaDescripcionInmovilizado
    {
        public static string Componer(string nombre, string producto, string numeroSerie)
        {
            const int maximo = ReglaPropuestasInmovilizados.LONGITUD_DESCRIPCION;
            string limpio = string.Join(" ", (nombre ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            string serie = $"n/s {numeroSerie?.Trim()}";
            string cola = $"ref.{producto?.Trim()} {serie}";
            if (cola.Length > maximo)
            {
                cola = serie;
            }
            int libres = maximo - cola.Length - 1;
            string corto = libres <= 0 ? string.Empty : limpio.Length <= libres ? limpio : limpio.Substring(0, libres).TrimEnd();
            return corto.Length == 0 ? cola : $"{corto} {cola}";
        }
    }

    /// <summary>
    /// NestoAPI#913: qué grupo de amortización se propone. Con los meses del alquiler, el de aparatos de esos meses (020 y 021 en la
    /// empresa 1); sin meses, o si no hay ninguno, el 019 «Herramientas y útiles», que es el que pone hoy el procedimiento. Los meses son
    /// GruposInmovilizado.NºCuotas. Los grupos con «*» delante son antiguos y no se ofrecen.
    /// </summary>
    public static class ReglaGrupoInmovilizado
    {
        public const string HERRAMIENTAS = "019";
        internal const string PREFIJO_APARATOS = "APARATOS";

        public static List<GrupoInmovilizadoDTO> Elegibles(IEnumerable<GrupoInmovilizadoDTO> grupos)
            => (grupos ?? Enumerable.Empty<GrupoInmovilizadoDTO>())
                .Where(g => !string.IsNullOrWhiteSpace(g.CuentaInmovilizado) && g.TieneCoeficiente && !(g.Descripcion ?? string.Empty).TrimStart().StartsWith("*", StringComparison.Ordinal))
                .OrderBy(g => g.Numero, StringComparer.Ordinal)
                .ToList();

        public static GrupoInmovilizadoDTO Proponer(IEnumerable<GrupoInmovilizadoDTO> grupos, int? meses, out string motivo)
        {
            List<GrupoInmovilizadoDTO> elegibles = Elegibles(grupos);
            GrupoInmovilizadoDTO herramientas = elegibles.FirstOrDefault(g => g.Numero?.Trim() == HERRAMIENTAS);
            if ((meses ?? 0) > 0)
            {
                GrupoInmovilizadoDTO deEsosMeses = elegibles.FirstOrDefault(g => g.Meses == meses
                    && (g.Descripcion ?? string.Empty).Trim().StartsWith(PREFIJO_APARATOS, StringComparison.OrdinalIgnoreCase));
                if (deEsosMeses != null)
                {
                    motivo = $"Alquiler a {meses} meses: se amortiza en los mismos.";
                    return deEsosMeses;
                }
                motivo = $"No hay ningún grupo de aparatos a {meses} meses: se propone el de herramientas. Compruébelo.";
                return herramientas;
            }
            motivo = herramientas == null
                ? "No está el grupo de herramientas: elíjalo usted."
                : $"El de siempre{(herramientas.Meses.HasValue ? $", a {herramientas.Meses} meses" : string.Empty)}. Si se alquila a 12 o 24 meses, indíquelo.";
            return herramientas;
        }
    }

    /// <summary>
    /// NestoAPI#913: LA REGLA (pura) de las series que se pueden pasar a inmovilizado y del plan completo. La situación de cada serie es la
    /// del corte 1 (<see cref="ReglaSituacionAparato"/>): vale la que está en stock por sus movimientos o, sin ningún movimiento, la que
    /// tiene registro en Alquileres o está en NumerosSerie; nunca la que nombra un inmovilizado vivo.
    /// </summary>
    public static class ReglaAltaInmovilizado
    {
        public const int LONGITUD_SERIE = 30;

        /// <summary>El de todos los inmovilizados (Carlos 30/12/26); se puede indicar otro.</summary>
        public const string CENTRO_COSTE = "CA";

        internal const int LONGITUD_DEPARTAMENTO = 3;

        internal const string SIN_IMPUTACION = "El asiento y el extracto de producto llevarán la delegación por defecto de quien lo crea, sin centro de coste ni departamento: falta lanzar el script Issue913d.";

        internal const string SIN_REGISTRO = "No hay registro en Alquileres con esta serie: no se enlaza ninguno. No hace falta para crearlo; hágalo después si quiere dejar apuntado dónde está el aparato.";

        private class Aparato
        {
            internal string Serie;
            internal List<MovimientoAparatoDTO> Movimientos;
            internal List<RegistroAparatoDTO> Registros;
            internal SituacionAparato Situacion;
            internal string Texto;
            internal bool EnStock => Situacion == SituacionAparato.EnStock || Situacion == SituacionAparato.SinRastro;
        }

        internal static NestoBusinessException Error(HttpStatusCode estado, string codigo, string mensaje, params (string Clave, object Valor)[] datos)
        {
            var contexto = new ErrorContext { ErrorCode = codigo };
            foreach ((string clave, object valor) in datos)
            {
                _ = contexto.WithData(clave, valor);
            }
            return new NestoBusinessException(mensaje, contexto) { StatusCode = estado, IsWarning = true };
        }

        private static bool EsDelProducto(string a, string producto) => ReglaSituacionAparato.Clave(a) == ReglaSituacionAparato.Clave(producto);

        /// <summary>Cada serie que consta del producto (compras, ventas, registros y NumerosSerie), con su situación sin contar los inmovilizados.</summary>
        private static List<Aparato> Aparatos(string producto, DatosAparatos datos)
        {
            List<MovimientoAparatoDTO> movimientos = ConstructorMovimientosAparato.Movimientos(new DatosAparatos
            {
                Productos = datos.Productos, Registros = datos.Registros, Ventas = datos.Ventas, Compras = datos.Compras
            }).Where(m => EsDelProducto(m.Producto, producto)).ToList();
            List<RegistroAparatoDTO> registros = (datos.Registros ?? new List<RegistroAparatoDTO>()).Where(r => EsDelProducto(r.Producto, producto)).ToList();
            return movimientos.Select(m => m.NumeroSerie)
                .Concat((datos.NumerosSerie ?? new List<NumeroSerieFila>()).Where(n => EsDelProducto(n.Producto, producto)).Select(n => n.NumeroSerie))
                .Where(s => ReglaSituacionAparato.Clave(s).Length > 0)
                .GroupBy(ReglaSituacionAparato.Clave)
                .Select(g =>
                {
                    List<MovimientoAparatoDTO> suyos = movimientos.Where(m => ReglaSituacionAparato.Clave(m.NumeroSerie) == g.Key).ToList();
                    List<RegistroAparatoDTO> regs = registros.Where(r => ReglaSituacionAparato.Clave(r.NumeroSerie) == g.Key).OrderByDescending(r => r.Numero).ToList();
                    return new Aparato
                    {
                        Serie = g.First().Trim(),
                        Movimientos = suyos,
                        Registros = regs,
                        Situacion = ReglaSituacionAparato.Calcular(suyos, regs.FirstOrDefault()),
                        Texto = ReglaSituacionAparato.Texto(suyos, regs.FirstOrDefault())
                    };
                })
                .ToList();
        }

        /// <summary>Los inmovilizados vivos de la empresa que nombran la serie (los de otro producto no; los que no dicen producto, sí).</summary>
        private static List<InmovilizadoAparatoFila> InmovilizadosConLaSerie(string producto, string serie, DatosAparatos datos)
            => (datos.Inmovilizados ?? new List<InmovilizadoAparatoFila>())
                .Where(i => i.Estado >= 0 && ReglaSituacionAparato.Clave(i.Empresa) == Constantes.Empresas.EMPRESA_POR_DEFECTO)
                .Where(i => ReglaSeriesDeFicha.Nombra(i, serie))
                .Where(i => ReglaSeriesDeFicha.Producto(i) == null || EsDelProducto(ReglaSeriesDeFicha.Producto(i), producto))
                .OrderBy(i => i.Numero, StringComparer.Ordinal)
                .ToList();

        public static List<StockAltaInmovilizadoDTO> Stock(DatosAltaInmovilizado alta)
            => (alta.Stock ?? new List<StockAltaFila>())
                .GroupBy(s => ReglaSituacionAparato.Clave(s.Almacen))
                .Select(g => new StockAltaInmovilizadoDTO
                {
                    Almacen = g.Key,
                    Cantidad = g.Sum(s => s.Cantidad),
                    CantidadEmpresa1 = g.Where(s => s.Empresa?.Trim() == Constantes.Empresas.EMPRESA_POR_DEFECTO).Sum(s => s.Cantidad),
                    ConUbicaciones = (alta.Almacenes ?? new List<AlmacenAltaFila>()).Any(a => ReglaSituacionAparato.Clave(a.Almacen) == g.Key && a.ConUbicaciones),
                    Huecos = (alta.Huecos ?? new List<HuecoAltaDTO>()).Where(h => ReglaSituacionAparato.Clave(h.Almacen) == g.Key && h.Cantidad > 0)
                        .OrderByDescending(h => h.Cantidad).ThenBy(h => h.Texto, StringComparer.Ordinal).ToList()
                })
                .Where(s => s.Cantidad != 0)
                .OrderByDescending(s => s.Almacen == Constantes.Almacenes.ALGETE).ThenBy(s => s.Almacen, StringComparer.Ordinal)
                .ToList();

        public static CandidatosInmovilizadoDTO Candidatos(string producto, string almacen, DatosAparatos datos, DatosAltaInmovilizado alta)
        {
            ProductoAparatoFila ficha = Ficha(producto, datos);
            string claveAlmacen = ReglaSituacionAparato.Clave(almacen);
            List<StockAltaInmovilizadoDTO> stock = Stock(alta);
            var resultado = new CandidatosInmovilizadoDTO
            {
                Producto = ficha.Producto?.Trim(),
                Nombre = ficha.Nombre?.Trim(),
                Stock = claveAlmacen.Length == 0 ? stock : stock.Where(s => s.Almacen == claveAlmacen).ToList()
            };
            // El almacén se elige siempre (no se da por hecho Algete): solo se propone si no hay otro
            List<StockAltaInmovilizadoDTO> conStock = resultado.Stock.Where(s => s.Cantidad > 0).ToList();
            resultado.AlmacenPropuesto = conStock.Count == 1 ? conStock[0].Almacen : null;
            resultado.Series = Aparatos(producto, datos)
                .Where(a => a.EnStock && !InmovilizadosConLaSerie(producto, a.Serie, datos).Any() && a.Registros.All(r => string.IsNullOrWhiteSpace(r.Inmovilizado)))
                .Select(a =>
                {
                    MovimientoAparatoDTO entrada = ReglaSituacionAparato.UltimoQueDecide(a.Movimientos);
                    RegistroAparatoDTO registro = a.Registros.Count == 1 ? a.Registros[0] : null;
                    return new SerieCandidataDTO
                    {
                        NumeroSerie = a.Serie,
                        Situacion = a.Texto,
                        AlmacenEntrada = entrada?.Almacen,
                        FechaEntrada = entrada?.Fecha,
                        Documento = entrada?.Documento,
                        Registro = registro?.Numero,
                        Cliente = registro?.Cliente?.Trim(),
                        NombreCliente = registro?.NombreCliente?.Trim(),
                        Aviso = AvisoSerie(a)
                    };
                })
                .OrderByDescending(s => claveAlmacen.Length > 0 && ReglaSituacionAparato.Clave(s.AlmacenEntrada) == claveAlmacen)
                .ThenBy(s => s.FechaEntrada ?? DateTime.MaxValue)
                .ThenBy(s => s.NumeroSerie, StringComparer.Ordinal)
                .ToList();
            if (!conStock.Any())
            {
                resultado.Avisos.Add($"No hay stock de {resultado.Producto}{(claveAlmacen.Length > 0 ? " en " + claveAlmacen : string.Empty)}: no se puede pasar a inmovilizado.");
            }
            if (!resultado.Series.Any())
            {
                resultado.Avisos.Add("No consta ninguna serie en stock de este producto: léala en el aparato y escríbala a mano.");
            }
            return resultado;
        }

        private static string AvisoSerie(Aparato a)
        {
            if (a.Registros.Count > 1)
            {
                return $"La serie está en {a.Registros.Count} registros de Alquileres ({string.Join(", ", a.Registros.Select(r => r.Numero).OrderBy(n => n))}).";
            }
            RegistroAparatoDTO registro = a.Registros.FirstOrDefault();
            if (registro != null && !string.IsNullOrWhiteSpace(registro.Cliente))
            {
                return $"El registro {registro.Numero} de Alquileres la tiene en el cliente {registro.Cliente.Trim()}{(string.IsNullOrWhiteSpace(registro.NombreCliente) ? string.Empty : $" ({registro.NombreCliente.Trim()})")}.";
            }
            return a.Situacion == SituacionAparato.SinRastro ? "No consta su compra: compruebe la serie en el aparato." : null;
        }

        private static ProductoAparatoFila Ficha(string producto, DatosAparatos datos)
            => (datos.Productos ?? new List<ProductoAparatoFila>()).FirstOrDefault(p => EsDelProducto(p.Producto, producto))
                ?? throw Error(HttpStatusCode.NotFound, CodigosAltaInmovilizado.PRODUCTO_NO_EXISTE, $"No existe el producto {producto?.Trim()}.");

        /// <summary>Todo lo que se haría, o la NestoBusinessException con el motivo (400, 404 o 409, de usted).</summary>
        public static ResultadoAltaInmovilizadoDTO Planificar(PeticionAltaInmovilizadoDTO peticion, DatosAparatos datos, DatosAltaInmovilizado alta)
        {
            string producto = peticion?.Producto?.Trim();
            string serie = peticion?.NumeroSerie?.Trim();
            string almacen = ReglaSituacionAparato.Clave(peticion?.Almacen);
            string centroCoste = ReglaSituacionAparato.Clave(peticion?.CentroCoste);
            centroCoste = centroCoste.Length > 0 ? centroCoste : CENTRO_COSTE;
            Exigir(!string.IsNullOrEmpty(producto), "Indique el producto.");
            Exigir(!string.IsNullOrEmpty(serie), "Indique el número de serie del aparato.");
            Exigir(serie.Length <= LONGITUD_SERIE, $"El número de serie no puede pasar de {LONGITUD_SERIE} caracteres.");
            Exigir(almacen.Length > 0, "Indique de qué almacén sale.");
            ProductoAparatoFila ficha = Ficha(producto, datos);
            producto = ficha.Producto.Trim();
            Exigir(alta.CentrosCoste.Any(c => ReglaSituacionAparato.Clave(c.Codigo) == centroCoste), $"El centro de coste {centroCoste} no existe o está anulado.");
            string delegacion = ReglaSituacionAparato.Clave(peticion.Delegacion);
            delegacion = delegacion.Length > 0 ? delegacion : almacen;
            Exigir(alta.Delegaciones.Any(d => ReglaSituacionAparato.Clave(d.Codigo) == delegacion), $"La delegación {delegacion} no existe: indique la del inmovilizado.");

            var plan = new ResultadoAltaInmovilizadoDTO
            {
                Ensayo = true,
                SePuedeCrear = alta.ProcedimientoPreparado && datos.ColumnasAparatoEnInmovilizados,
                Producto = producto,
                Nombre = ficha.Nombre?.Trim(),
                Almacen = almacen,
                Delegacion = delegacion,
                CentroCoste = centroCoste
            };

            Imputar(plan, peticion.Departamento, alta);
            Serie(plan, serie, peticion, datos);
            Salida(plan, peticion, alta);

            GrupoInmovilizadoDTO grupo;
            if (string.IsNullOrWhiteSpace(peticion.Grupo))
            {
                grupo = ReglaGrupoInmovilizado.Proponer(alta.Grupos, peticion.Meses, out string motivo);
                Exigir(grupo != null, "No se ha podido proponer un grupo de amortización: elíjalo usted.");
                plan.Avisos.Add($"Grupo {grupo.Numero.Trim()}. {motivo}");
            }
            else
            {
                grupo = ReglaGrupoInmovilizado.Elegibles(alta.Grupos).FirstOrDefault(g => ReglaSituacionAparato.Clave(g.Numero) == ReglaSituacionAparato.Clave(peticion.Grupo));
                Exigir(grupo != null, $"El grupo de amortización {peticion.Grupo.Trim()} no existe o ya no se usa.");
                if ((peticion.Meses ?? 0) > 0 && grupo.Meses != peticion.Meses)
                {
                    plan.Avisos.Add($"El alquiler es a {peticion.Meses} meses y el grupo {grupo.Numero.Trim()} amortiza en {grupo.Meses}.");
                }
            }
            plan.Grupo = grupo.Numero.Trim();
            plan.NombreGrupo = grupo.Descripcion?.Trim();
            plan.Meses = grupo.Meses;
            plan.CuentaInmovilizado = grupo.CuentaInmovilizado.Trim();

            if (!alta.PrecioMedio.HasValue)
            {
                throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.SIN_PRECIO_MEDIO, $"El producto {producto} no tiene precio medio: no se sabe por cuánto entra en el inmovilizado.");
            }
            plan.Importe = alta.PrecioMedio.Value;
            if (plan.Importe <= 0)
            {
                plan.Avisos.Add($"El precio medio del producto es {plan.Importe:N2} €: el inmovilizado se quedaría sin valor que amortizar.");
            }
            plan.Descripcion = ReglaDescripcionInmovilizado.Componer(plan.Nombre, producto, plan.NumeroSerie);
            if (!plan.SePuedeCrear)
            {
                plan.Avisos.Add("Todavía no se puede crear desde aquí: falta lanzar el script Issue913c en la base de datos. Esto es solo la vista previa.");
            }
            plan.Pasos = Pasos(plan);
            return plan;
        }

        /// <summary>La delegación, el centro de coste y el departamento del extracto y del asiento: los de la ficha, si el procedimiento los admite.</summary>
        private static void Imputar(ResultadoAltaInmovilizadoDTO plan, string pedido, DatosAltaInmovilizado alta)
        {
            plan.ImputaElAsiento = alta.ProcedimientoConImputacion;
            if (!plan.ImputaElAsiento)
            {
                plan.Avisos.Add(SIN_IMPUTACION);
                return;
            }
            string delCentro = DepartamentoDelCentro(alta, plan.CentroCoste);
            string departamento = ReglaSituacionAparato.Clave(pedido);
            departamento = departamento.Length > 0 ? departamento : delCentro;
            Exigir(departamento != null, $"El centro de coste {plan.CentroCoste} no tiene departamento en su ficha: indique usted el departamento del asiento.");
            Exigir(departamento.Length <= LONGITUD_DEPARTAMENTO, $"El departamento {departamento} no puede pasar de {LONGITUD_DEPARTAMENTO} caracteres.");
            plan.Departamento = departamento;
            if (departamento != delCentro
                && !alta.Departamentos.Any(d => ReglaSituacionAparato.Clave(d.Codigo) == departamento && ReglaSituacionAparato.Clave(d.Delegacion) == plan.Delegacion))
            {
                plan.Avisos.Add($"El departamento {departamento} no existe en la delegación {plan.Delegacion}: compruebe que es el que quiere.");
            }
        }

        /// <summary>
        /// El departamento del asiento es el del centro de coste, aunque no exista en la delegación (REI no tiene ADM y hay apuntes REI/ADM/CA):
        /// vacío no debe ir (Carlos 30/12/26). Null si el centro no está o no lo tiene.
        /// </summary>
        internal static string DepartamentoDelCentro(DatosAltaInmovilizado alta, string centroCoste)
        {
            string departamento = ReglaSituacionAparato.Clave(alta.CentrosCoste.FirstOrDefault(c => ReglaSituacionAparato.Clave(c.Codigo) == ReglaSituacionAparato.Clave(centroCoste))?.Departamento);
            return departamento.Length > 0 ? departamento : null;
        }

        private static void Exigir(bool cumple, string mensaje)
        {
            if (!cumple)
            {
                throw Error(HttpStatusCode.BadRequest, CodigosAltaInmovilizado.DATOS_INCOMPLETOS, mensaje);
            }
        }

        private static void Serie(ResultadoAltaInmovilizadoDTO plan, string serie, PeticionAltaInmovilizadoDTO peticion, DatosAparatos datos)
        {
            List<InmovilizadoAparatoFila> otros = InmovilizadosConLaSerie(plan.Producto, serie, datos);
            if (otros.Any())
            {
                string numeros = string.Join(", ", otros.Select(i => i.Numero.Trim()));
                throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.SERIE_EN_OTRO,
                    $"La serie {serie} ya figura en {(otros.Count == 1 ? "el inmovilizado" : "los inmovilizados")} {numeros} ({otros[0].Descripcion?.Trim()}). " +
                    "Compruebe la serie en el aparato; si es esta, corrija antes la otra ficha.",
                    ("inmovilizados", otros.Select(i => i.Numero.Trim()).ToList()));
            }
            List<Aparato> aparatos = Aparatos(plan.Producto, datos);
            Aparato aparato = aparatos.FirstOrDefault(a => ReglaSituacionAparato.MismaSerie(a.Serie, serie));
            if (aparato == null)
            {
                List<string> parecidas = aparatos.Where(a => ReglaSeriesParecidas.Normalizar(a.Serie) == ReglaSeriesParecidas.Normalizar(serie)).Select(a => a.Serie).ToList();
                string pista = parecidas.Any() ? $" Se parece a {string.Join(", ", parecidas)}: si es la misma, elija esa." : string.Empty;
                if (!peticion.ConfirmarSerieNoConocida)
                {
                    throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.SERIE_NO_CONOCIDA,
                        $"La serie {serie} no consta en ninguna compra, venta ni registro del producto {plan.Producto}.{pista} Si la ha leído en el aparato, confírmelo.",
                        ("puedeConfirmar", true), ("parecidas", parecidas));
                }
                if (peticion.Registro.HasValue)
                {
                    throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.REGISTRO_NO_ENLAZABLE, $"El registro {peticion.Registro} de Alquileres no es de la serie {serie}.");
                }
                plan.NumeroSerie = serie;
                plan.Avisos.Add($"La serie {serie} no consta en ningún sitio: se guarda como la ha escrito usted y queda apuntado.{pista}");
                plan.Avisos.Add(SIN_REGISTRO);
                return;
            }
            if (!aparato.EnStock)
            {
                throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.SERIE_NO_EN_STOCK, $"La serie {aparato.Serie} no consta en stock. {aparato.Texto}");
            }
            plan.NumeroSerie = aparato.Serie;
            plan.SerieConocida = true;
            string aviso = AvisoSerie(aparato);
            if (aviso != null && aparato.Registros.Count <= 1)
            {
                plan.Avisos.Add(aviso);
            }

            List<RegistroAparatoDTO> registros = aparato.Registros;
            if (peticion.Registro.HasValue)
            {
                registros = registros.Where(r => r.Numero == peticion.Registro.Value).ToList();
                if (!registros.Any())
                {
                    throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.REGISTRO_NO_ENLAZABLE, $"El registro {peticion.Registro} de Alquileres no es de la serie {aparato.Serie}.");
                }
            }
            if (!registros.Any())
            {
                plan.Avisos.Add(SIN_REGISTRO);
                return;
            }
            string motivo = ReglaPropuestasInmovilizados.MotivoNoEnlazable(registros, Constantes.Empresas.EMPRESA_POR_DEFECTO, "nuevo");
            if (motivo != null)
            {
                throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.REGISTRO_NO_ENLAZABLE, motivo, ("registros", registros.Select(r => r.Numero).ToList()));
            }
            plan.Registro = registros[0].Numero;
        }

        /// <summary>De dónde sale la unidad: lo mismo que exige el procedimiento (la empresa 1, y su hueco si el almacén tiene ubicaciones), dicho antes y claro.</summary>
        private static void Salida(ResultadoAltaInmovilizadoDTO plan, PeticionAltaInmovilizadoDTO peticion, DatosAltaInmovilizado alta)
        {
            StockAltaInmovilizadoDTO stock = Stock(alta).FirstOrDefault(s => s.Almacen == plan.Almacen);
            if (stock == null || stock.Cantidad < 1)
            {
                throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.SIN_STOCK, $"No hay stock de {plan.Producto} en {plan.Almacen}.");
            }
            plan.StockAntes = stock.Cantidad;
            plan.StockDespues = stock.Cantidad - 1;
            if (stock.CantidadEmpresa1 < 1)
            {
                throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.SIN_STOCK,
                    $"En {plan.Almacen} hay {stock.Cantidad} de {plan.Producto}, pero no en la empresa 1, que es de la que sale el inmovilizado.");
            }
            if (!stock.ConUbicaciones)
            {
                return;
            }
            bool indicado = !string.IsNullOrWhiteSpace(peticion.Pasillo) || !string.IsNullOrWhiteSpace(peticion.Fila) || !string.IsNullOrWhiteSpace(peticion.Columna);
            if (indicado)
            {
                plan.HuecoElegido = stock.Huecos.FirstOrDefault(h => ReglaSituacionAparato.Clave(h.Pasillo) == ReglaSituacionAparato.Clave(peticion.Pasillo)
                    && ReglaSituacionAparato.Clave(h.Fila) == ReglaSituacionAparato.Clave(peticion.Fila)
                    && ReglaSituacionAparato.Clave(h.Columna) == ReglaSituacionAparato.Clave(peticion.Columna));
                if (plan.HuecoElegido == null)
                {
                    throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.SIN_STOCK,
                        $"No hay ninguna unidad de {plan.Producto} en el hueco {peticion.Pasillo?.Trim()}-{peticion.Fila?.Trim()}-{peticion.Columna?.Trim()} de {plan.Almacen}.");
                }
            }
            else if (stock.Huecos.Count == 1)
            {
                plan.HuecoElegido = stock.Huecos[0];
            }
            else if (stock.Huecos.Count == 0)
            {
                throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.SIN_STOCK, $"{plan.Producto} tiene stock en {plan.Almacen}, pero no está ubicado en ningún hueco: ubíquelo antes.");
            }
            else
            {
                throw Error(HttpStatusCode.Conflict, CodigosAltaInmovilizado.HUECO_SIN_ELEGIR,
                    $"{plan.Producto} está en {stock.Huecos.Count} huecos de {plan.Almacen} ({string.Join(", ", stock.Huecos.Select(h => h.Texto))}): indique de cuál sale.",
                    ("huecos", stock.Huecos.Select(h => h.Texto).ToList()));
            }
            plan.Hueco = plan.HuecoElegido.Texto;
        }

        private static List<string> Pasos(ResultadoAltaInmovilizadoDTO p)
        {
            var pasos = new List<string>
            {
                $"Se da de baja 1 unidad de {p.Producto} en {p.Almacen}{(p.Hueco == null ? string.Empty : $" (hueco {p.Hueco})")}: de {p.StockAntes} pasa a {p.StockDespues}.",
                $"Se crea el inmovilizado «{p.Descripcion}», delegación {p.Delegacion}, centro de coste {p.CentroCoste}.",
                $"Se amortiza en {(p.Meses.HasValue ? p.Meses + " meses" : "los meses de su grupo")} (grupo {p.Grupo}, {p.NombreGrupo}).",
                $"Se contabilizan {p.Importe:N2} € en la cuenta {p.CuentaInmovilizado}{(p.ImputaElAsiento ? $", delegación {p.Delegacion}, centro de coste {p.CentroCoste} y departamento {p.Departamento}" : string.Empty)}."
            };
            if (p.Registro.HasValue)
            {
                pasos.Add($"El registro {p.Registro} de Alquileres queda enlazado con el inmovilizado.");
            }
            return pasos;
        }
    }

    // ---------------------------------------------------------------- servicio

    public interface ILectorAltaInmovilizado
    {
        /// <summary>Con <paramref name="producto"/> null, solo los grupos, centros de coste y delegaciones.</summary>
        Task<DatosAltaInmovilizado> Leer(string producto);
    }

    public interface IEscritorAltaInmovilizado
    {
        /// <summary>
        /// Todo o nada: bloquea las altas, vuelve a calcular el plan con <paramref name="replanificar"/>, llama al procedimiento y rellena el
        /// aparato, el enlace y el rastro. Devuelve el plan con el número creado.
        /// </summary>
        Task<ResultadoAltaInmovilizadoDTO> Crear(Func<Task<ResultadoAltaInmovilizadoDTO>> replanificar, string usuario);
    }

    public interface IServicioAltaInmovilizado
    {
        Task<CandidatosInmovilizadoDTO> Candidatos(string producto, string almacen);
        Task<GruposAltaInmovilizadoDTO> Grupos(int? meses);
        Task<ResultadoAltaInmovilizadoDTO> Crear(PeticionAltaInmovilizadoDTO peticion, bool ensayo, string usuario);
    }

    public class ServicioAltaInmovilizado : IServicioAltaInmovilizado
    {
        private readonly ILectorAparatos aparatos;
        private readonly ILectorAltaInmovilizado lector;
        private readonly IEscritorAltaInmovilizado escritor;

        public ServicioAltaInmovilizado(ILectorAparatos aparatos, ILectorAltaInmovilizado lector, IEscritorAltaInmovilizado escritor)
        {
            this.aparatos = aparatos ?? throw new ArgumentNullException(nameof(aparatos));
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
            this.escritor = escritor ?? throw new ArgumentNullException(nameof(escritor));
        }

        public async Task<CandidatosInmovilizadoDTO> Candidatos(string producto, string almacen)
        {
            if (string.IsNullOrWhiteSpace(producto))
            {
                throw ReglaAltaInmovilizado.Error(HttpStatusCode.BadRequest, CodigosAltaInmovilizado.DATOS_INCOMPLETOS, "Indique el producto.");
            }
            DatosAparatos datos = await aparatos.Leer(new FiltroAparatos { Producto = producto.Trim() }).ConfigureAwait(false);
            return ReglaAltaInmovilizado.Candidatos(producto.Trim(), almacen, datos, await lector.Leer(producto.Trim()).ConfigureAwait(false));
        }

        public async Task<GruposAltaInmovilizadoDTO> Grupos(int? meses)
        {
            DatosAltaInmovilizado alta = await lector.Leer(null).ConfigureAwait(false);
            GrupoInmovilizadoDTO propuesto = ReglaGrupoInmovilizado.Proponer(alta.Grupos, meses, out string motivo);
            List<GrupoInmovilizadoDTO> grupos = ReglaGrupoInmovilizado.Elegibles(alta.Grupos);
            foreach (GrupoInmovilizadoDTO g in grupos)
            {
                g.Propuesto = ReferenceEquals(g, propuesto);
            }
            return new GruposAltaInmovilizadoDTO
            {
                Grupos = grupos,
                GrupoPropuesto = propuesto?.Numero?.Trim(),
                Motivo = motivo,
                CentroCostePropuesto = alta.CentrosCoste.FirstOrDefault(c => ReglaSituacionAparato.Clave(c.Codigo) == ReglaAltaInmovilizado.CENTRO_COSTE)?.Codigo?.Trim(),
                DepartamentoPropuesto = ReglaAltaInmovilizado.DepartamentoDelCentro(alta, ReglaAltaInmovilizado.CENTRO_COSTE),
                Departamentos = alta.Departamentos,
                CentrosCoste = alta.CentrosCoste,
                Delegaciones = alta.Delegaciones
            };
        }

        public async Task<ResultadoAltaInmovilizadoDTO> Crear(PeticionAltaInmovilizadoDTO peticion, bool ensayo, string usuario)
        {
            if (string.IsNullOrWhiteSpace(peticion?.Producto))
            {
                throw ReglaAltaInmovilizado.Error(HttpStatusCode.BadRequest, CodigosAltaInmovilizado.DATOS_INCOMPLETOS, "Indique el producto.");
            }
            ResultadoAltaInmovilizadoDTO plan = await Planificar(peticion).ConfigureAwait(false);
            if (ensayo)
            {
                return plan;
            }
            if (!plan.SePuedeCrear)
            {
                throw ReglaAltaInmovilizado.Error(HttpStatusCode.ServiceUnavailable, CodigosAltaInmovilizado.SIN_SCRIPT,
                    "Todavía no se puede crear el inmovilizado desde aquí: falta lanzar el script Issue913c en la base de datos. No se ha guardado nada; avise a Informática.");
            }
            return await escritor.Crear(() => Planificar(peticion), usuario).ConfigureAwait(false);
        }

        private async Task<ResultadoAltaInmovilizadoDTO> Planificar(PeticionAltaInmovilizadoDTO peticion)
        {
            string producto = peticion.Producto.Trim();
            DatosAparatos datos = await aparatos.Leer(new FiltroAparatos { Producto = producto }).ConfigureAwait(false);
            return ReglaAltaInmovilizado.Planificar(peticion, datos, await lector.Leer(producto).ConfigureAwait(false));
        }
    }
}
