using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Aparatos
{
    // NestoAPI#913 (Carlos 30/12/26): los descuadres A LA VISTA en la ventana de Alquileres, registro a registro.

    public class AvisoAparatoDTO
    {
        public MotivoDescuadreAparato Motivo { get; set; }
        public string Texto { get; set; }
    }

    public class AvisosRegistroAparatoDTO
    {
        public string Empresa { get; set; }
        public int Registro { get; set; }
        public List<AvisoAparatoDTO> Avisos { get; set; } = new List<AvisoAparatoDTO>();
    }

    /// <summary>
    /// La serie de cada registro frente a las fichas de inmovilizado (pura). Repetida = la de su ficha (o, sin ficha, la suya) está en
    /// otra ficha viva de la misma empresa y del mismo producto, por la columna o por el texto. Se indexa una vez para todos los registros.
    /// </summary>
    internal class IndiceSeriesInmovilizado
    {
        private readonly Dictionary<string, InmovilizadoAparatoFila> fichas;
        private readonly Dictionary<string, string> productoDelRegistro;
        private readonly ILookup<string, (InmovilizadoAparatoFila Ficha, SerieLeidaInmovilizado Serie)> porProducto;
        private readonly bool conColumnas;

        internal IndiceSeriesInmovilizado(DatosAparatos datos)
        {
            conColumnas = datos?.ColumnasAparatoEnInmovilizados == true;
            List<InmovilizadoAparatoFila> todas = datos?.Inmovilizados ?? new List<InmovilizadoAparatoFila>();
            fichas = todas.GroupBy(Clave).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            // La ficha que no dice su producto es del aparato del registro que la pone
            productoDelRegistro = (datos?.Registros ?? new List<RegistroAparatoDTO>())
                .Where(r => !string.IsNullOrWhiteSpace(r.Inmovilizado))
                .GroupBy(r => ReglaPropuestasInmovilizados.ClaveInmovilizado(r.Empresa, r.Inmovilizado))
                .ToDictionary(g => g.Key, g => g.First().Producto, StringComparer.Ordinal);
            porProducto = todas.Where(f => f.Estado >= 0)
                .SelectMany(f => ReglaSeriesDeFicha.Series(f).Select(s => (Ficha: f, Serie: s)))
                .ToLookup(x => ClaveProducto(x.Ficha.Empresa, Producto(x.Ficha)));
        }

        private static string Clave(InmovilizadoAparatoFila f) => ReglaPropuestasInmovilizados.ClaveInmovilizado(f.Empresa, f.Numero);

        private static string ClaveProducto(string empresa, string producto) => ReglaSituacionAparato.Clave(empresa) + "|" + ReglaSituacionAparato.Clave(producto);

        private string Producto(InmovilizadoAparatoFila f)
            => ReglaSeriesDeFicha.Producto(f) ?? (productoDelRegistro.TryGetValue(Clave(f), out string p) ? p : null);

        internal List<AvisoAparatoDTO> Avisos(RegistroAparatoDTO registro)
        {
            var avisos = new List<AvisoAparatoDTO>();
            if (registro == null || ReglaSituacionAparato.Clave(registro.Producto).Length == 0)
            {
                return avisos;
            }
            InmovilizadoAparatoFila ficha = null;
            if (!string.IsNullOrWhiteSpace(registro.Inmovilizado))
            {
                _ = fichas.TryGetValue(ReglaPropuestasInmovilizados.ClaveInmovilizado(registro.Empresa, registro.Inmovilizado), out ficha);
                ficha = ficha?.Estado >= 0 ? ficha : null; // no existe o anulada: ya lo dice InmovilizadoSinFicha
            }

            List<SerieLeidaInmovilizado> suyas = ficha != null ? ReglaSeriesDeFicha.Series(ficha)
                : ReglaSituacionAparato.Clave(registro.NumeroSerie).Length > 0
                    ? new List<SerieLeidaInmovilizado> { new SerieLeidaInmovilizado { Serie = registro.NumeroSerie.Trim(), PrimerTramo = registro.NumeroSerie.Trim() } }
                    : new List<SerieLeidaInmovilizado>();
            string producto = ficha != null ? Producto(ficha) : registro.Producto;
            var repetidas = porProducto[ClaveProducto(registro.Empresa, producto)]
                .Where(x => ficha == null || Clave(x.Ficha) != Clave(ficha))
                .Where(x => suyas.Any(s => ReglaSeriesDeFicha.EsLaMisma(s, x.Serie)))
                .ToList();
            List<string> numeros = repetidas.Select(x => x.Ficha.Numero?.Trim()).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
            // Con ficha basta otra; sin ficha, la serie solo está repetida si la nombran dos (una sola es «InmovilizadoSinEnlazar»)
            if (numeros.Count >= (ficha != null ? 1 : 2))
            {
                avisos.Add(new AvisoAparatoDTO
                {
                    Motivo = MotivoDescuadreAparato.SerieRepetidaEnInmovilizado,
                    Texto = $"La misma serie ({repetidas[0].Serie.Serie}) figura en {(numeros.Count == 1 ? "el inmovilizado" : "los inmovilizados")} {string.Join(", ", numeros)}."
                });
            }

            if (ficha == null)
            {
                return avisos;
            }
            SerieLeidaInmovilizado leida = ReglaSerieInmovilizado.DeFicha(ficha);
            if (ReglaPropuestasInmovilizados.EsDeOtraSerie(leida, registro.NumeroSerie))
            {
                avisos.Add(new AvisoAparatoDTO
                {
                    Motivo = MotivoDescuadreAparato.SerieNoCoincideConInmovilizado,
                    Texto = $"La serie del registro es {registro.NumeroSerie.Trim()}, pero la del inmovilizado {ficha.Numero?.Trim()} es {leida.Serie}."
                });
            }
            if (conColumnas && (string.IsNullOrWhiteSpace(ficha.NumeroSerie) || string.IsNullOrWhiteSpace(ficha.Producto)))
            {
                avisos.Add(new AvisoAparatoDTO
                {
                    Motivo = MotivoDescuadreAparato.InmovilizadoSinSerie,
                    Texto = $"La ficha del inmovilizado {ficha.Numero?.Trim()} no tiene puestos el producto y el número de serie."
                });
            }
            return avisos;
        }
    }

    /// <summary>
    /// Los avisos de cada registro (pura): los del informe de descuadres de su aparato y, registro a registro, los de su ficha de
    /// inmovilizado. Solo los registros con algún aviso; con <c>cliente</c>, solo los de ese cliente.
    /// </summary>
    public static class ReglaAvisosAparatos
    {
        public static List<AvisosRegistroAparatoDTO> Calcular(DatosAparatos datos, string cliente = null)
        {
            datos = datos ?? new DatosAparatos();
            List<RegistroAparatoDTO> registros = datos.Registros ?? new List<RegistroAparatoDTO>();
            var indice = new IndiceSeriesInmovilizado(datos);
            // soloListaAlquileres: sin los inmovilizados que no son de ningún aparato (no tienen registro donde señalarlos)
            ILookup<string, DescuadreAparatoDTO> porAparato = ReglaDescuadresAparatos.Calcular(datos, soloListaAlquileres: true, maximo: int.MaxValue).Descuadres
                .ToLookup(d => Aparato(d.Producto, d.NumeroSerie));
            string claveCliente = ReglaSituacionAparato.Clave(cliente);
            return registros
                .Where(r => claveCliente.Length == 0 || ReglaSituacionAparato.Clave(r.Cliente) == claveCliente)
                .OrderBy(r => r.Empresa?.Trim(), StringComparer.Ordinal).ThenBy(r => r.Numero)
                .Select(r => new AvisosRegistroAparatoDTO
                {
                    Empresa = r.Empresa?.Trim(),
                    Registro = r.Numero,
                    Avisos = indice.Avisos(r)
                        .Concat(porAparato[Aparato(r.Producto, r.NumeroSerie)]
                            .SelectMany(d => d.Motivos.Zip(d.TextosMotivos, (m, t) => new AvisoAparatoDTO { Motivo = m, Texto = t }))
                            .Where(a => a.Motivo != MotivoDescuadreAparato.SerieRepetidaEnInmovilizado && a.Motivo != MotivoDescuadreAparato.SerieNoCoincideConInmovilizado))
                        .ToList()
                })
                .Where(a => a.Avisos.Any())
                .ToList();
        }

        private static string Aparato(string producto, string serie) => ReglaSituacionAparato.Clave(producto) + "|" + ReglaSituacionAparato.Clave(serie);
    }
}
