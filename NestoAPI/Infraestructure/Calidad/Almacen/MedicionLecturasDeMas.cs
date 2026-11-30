using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Calidad.Almacen
{
    // NestoAPI#914 (Carlos 30/11/26: «medir por la noche (en Hangfire) si ha pasado más veces y si hay casos que se nos hayan podido escapar»).
    // Lo que lee el job (en crudo) y LA REGLA que lo clasifica (pura, probada con datos en memoria). Ver docs/claude/calidad-kpi.md.

    /// <summary>Un producto de una recogida en el que lo leído neto (sin faltas) pasa de lo esperado hoy.</summary>
    public class SospechosoLecturaDeMas
    {
        public string TipoOrigen { get; set; }
        public int NumeroOrigen { get; set; }
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public int Cogidas { get; set; }
        public int Faltas { get; set; }
        /// <summary>Lo que se espera hoy (PICK: Cantidad − Recoger de las líneas con ese picking; REPO: la salida del traspaso). Null: nada.</summary>
        public int? Esperado { get; set; }
        /// <summary>PICK: lo de esas líneas ya en albarán o factura (Estado ≥ 2).</summary>
        public int? Servido { get; set; }
        /// <summary>
        /// Lo que pedían las paradas cuando se leyó: la suma de los TotalParada DISTINTOS de las lecturas (NestoAPI#713). Null sin la columna o
        /// sin el dato. Si es mayor que lo esperado hoy, las líneas cambiaron (o se sacó un pedido) después de leer.
        /// </summary>
        public int? EsperadoAlLeer { get; set; }
        /// <summary>La primera lectura del recorrido de la recogida.</summary>
        public DateTime FechaPrimeraLectura { get; set; }
    }

    /// <summary>Una lectura (no falta) del recorrido de un producto sospechoso, una a una, para la huella.</summary>
    public class LecturaSospechosaDeMas
    {
        public string TipoOrigen { get; set; }
        public int NumeroOrigen { get; set; }
        public string Producto { get; set; }
        public string Usuario { get; set; }
        public string Dispositivo { get; set; }
        public int Cantidad { get; set; }
        public DateTime FechaEscaneo { get; set; }
        /// <summary>Cuándo la guardó el servidor (la diferencia con FechaEscaneo es lo que tardó en subir).</summary>
        public DateTime FechaRegistro { get; set; }
    }

    /// <summary>Lo metido y dado por falta en el packing de un producto de un picking (todos sus pedidos).</summary>
    public class PackingSospechosoDeMas
    {
        public int Picking { get; set; }
        public string Producto { get; set; }
        public int Metidas { get; set; }
        public int Faltas { get; set; }
    }

    /// <summary>Lo que apuntó la tienda al recibir (dbo.DiferenciasReposiciones) de un producto de un traspaso.</summary>
    public class DiferenciaReposicionDeMas
    {
        public int Traspaso { get; set; }
        public string Producto { get; set; }
        /// <summary>Leído − Enviado: positivo, sobra.</summary>
        public int Diferencia { get; set; }
        public string Resolucion { get; set; }
    }

    public class LecturaMedicionLecturasDeMas
    {
        public List<SospechosoLecturaDeMas> Sospechosos { get; set; } = new List<SospechosoLecturaDeMas>();
        public List<LecturaSospechosaDeMas> Lecturas { get; set; } = new List<LecturaSospechosaDeMas>();
        public List<PackingSospechosoDeMas> Packing { get; set; } = new List<PackingSospechosoDeMas>();
        public List<DiferenciaReposicionDeMas> Diferencias { get; set; } = new List<DiferenciaReposicionDeMas>();
        /// <summary>Existe dbo.DiferenciasReposiciones (si no, lo de la tienda no se sabe).</summary>
        public bool HayDiferencias { get; set; } = true;
        public List<string> Avisos { get; set; } = new List<string>();
    }

    public static class ClasesLecturaDeMas
    {
        /// <summary>(i) Lecturas de dos o más personas o dispositivos: la carrera de las dos PDA.</summary>
        public const string CARRERA = "Carrera";
        /// <summary>(ii) Un solo dispositivo y una sola persona: otra causa (doble lectura, tecleo…).</summary>
        public const string UN_SOLO_DISPOSITIVO = "UnSoloDispositivo";
        /// <summary>Falso positivo conocido (ver <see cref="MotivosDescarteLecturaDeMas"/>).</summary>
        public const string DESCARTADO = "Descartado";
    }

    public static class MotivosDescarteLecturaDeMas
    {
        /// <summary>PICK: el producto ya no tiene ninguna línea con ese picking (un pedido sacado del picking, NestoAPI#590).</summary>
        public const string FUERA_DEL_PICKING = "ProductoFueraDelPicking";
        /// <summary>REPO: el traspaso ya no tiene salida de ese producto.</summary>
        public const string FUERA_DE_LA_REPOSICION = "ProductoFueraDeLaReposicion";
        /// <summary>Cuando se leyó, las paradas pedían eso o más (TotalParada): las líneas cambiaron después o se sacó un pedido.</summary>
        public const string ESPERADO_CAMBIADO = "EsperadoCambiadoDespues";
    }

    public static class DespuesLecturaDeMas
    {
        /// <summary>PICK: en el packing se metió lo esperado o menos: lo de más no llegó a la caja.</summary>
        public const string CORREGIDO_EN_PACKING = "CorregidoEnPacking";
        /// <summary>PICK: en el packing se metió más de lo esperado: salió de más.</summary>
        public const string SALIO_DE_MAS = "SalioDeMas";
        /// <summary>PICK: no se empaquetó con Ariadna (o aún no): no se sabe.</summary>
        public const string SIN_PACKING = "SinPackingConAriadna";
        /// <summary>REPO: la tienda lo apuntó como sobra en Diferencias de reposición.</summary>
        public const string SOBRA_EN_TIENDA = "SobraEnTienda";
        /// <summary>REPO: la tienda no apuntó sobra (aún sin recibir, se devolvió antes de salir o no se vio).</summary>
        public const string SIN_SOBRA_APUNTADA = "SinSobraApuntada";
        /// <summary>REPO sin dbo.DiferenciasReposiciones: no se sabe.</summary>
        public const string SIN_DATOS_TIENDA = "SinDatosDeLaTienda";
    }

    /// <summary>Un caso medido (una fila de dbo.CalidadLecturasDeMas).</summary>
    public class CasoLecturaDeMasDTO
    {
        public string Empresa { get; set; }
        public string TipoOrigen { get; set; }
        public int NumeroOrigen { get; set; }
        public string Producto { get; set; }
        public string Descripcion { get; set; }
        public DateTime FechaPrimeraLectura { get; set; }
        public int? Esperado { get; set; }
        public int Cogidas { get; set; }
        /// <summary>Lo leído de más (con el esperado de cuando se leyó, si era mayor).</summary>
        public int DeMas { get; set; }
        public int Faltas { get; set; }
        /// <summary><see cref="ClasesLecturaDeMas"/>.</summary>
        public string Clase { get; set; }
        /// <summary><see cref="MotivosDescarteLecturaDeMas"/> (solo Descartado).</summary>
        public string MotivoDescarte { get; set; }
        /// <summary>Quién leyó algo (sin dominio, «Pedro y Andre»).</summary>
        public string Usuarios { get; set; }
        public int Personas { get; set; }
        public int Dispositivos { get; set; }
        /// <summary>Lo más que tardó en subir una de sus lecturas (FechaRegistro − FechaEscaneo), en segundos.</summary>
        public int? RetrasoMaximoSegundos { get; set; }
        /// <summary>Quién subió esa lectura (la que más tardó).</summary>
        public string SubioTarde { get; set; }
        /// <summary>Los segundos que separan las lecturas más cercanas de dos personas o dispositivos distintos (solo Carrera).</summary>
        public int? SegundosEntreLecturas { get; set; }
        /// <summary><see cref="DespuesLecturaDeMas"/> (null en los descartados).</summary>
        public string Despues { get; set; }
        /// <summary>SalioDeMas: lo metido de más en el packing; SobraEnTienda: la sobra apuntada.</summary>
        public int? UnidadesDespues { get; set; }
        public DateTime MedidoEl { get; set; }
    }

    public class GrupoLecturasDeMasDTO
    {
        public int Casos { get; set; }
        public int Unidades { get; set; }
        public int Pickings { get; set; }
        public int Reposiciones { get; set; }
        /// <summary>Cuántos casos con cada «después» (CorregidoEnPacking, SalioDeMas…).</summary>
        public Dictionary<string, int> Despues { get; set; } = new Dictionary<string, int>();
    }

    public class ResumenLecturasDeMasDTO
    {
        public GrupoLecturasDeMasDTO Carrera { get; set; } = new GrupoLecturasDeMasDTO();
        public GrupoLecturasDeMasDTO UnSoloDispositivo { get; set; } = new GrupoLecturasDeMasDTO();
        public int Descartados { get; set; }
        public Dictionary<string, int> DescartadosPorMotivo { get; set; } = new Dictionary<string, int>();
    }

    /// <summary>GET api/Calidad/Almacen/LecturasDeMas.</summary>
    public class LecturasDeMasMedidasDTO
    {
        public string Empresa { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        /// <summary>La última vez que se midió algo del periodo (null: nunca).</summary>
        public DateTime? MedidoEl { get; set; }
        public ResumenLecturasDeMasDTO Resumen { get; set; } = new ResumenLecturasDeMasDTO();
        /// <summary>Los casos, primero las carreras, de lo más reciente a lo más antiguo.</summary>
        public List<CasoLecturaDeMasDTO> Casos { get; set; } = new List<CasoLecturaDeMasDTO>();
        public string Aviso { get; set; }
    }

    /// <summary>POST api/Calidad/Almacen/LecturasDeMas/Medir (202).</summary>
    public class LanzamientoLecturasDeMasDTO
    {
        public string JobId { get; set; }
        /// <summary>Cuándo arrancará (hora de Madrid).</summary>
        public DateTime Programado { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>LA REGLA del job (pura).</summary>
    public static class ReglaMedicionLecturasDeMas
    {
        private static string Clave(string producto) => producto?.Trim().ToUpperInvariant() ?? string.Empty;

        public static List<CasoLecturaDeMasDTO> Clasificar(string empresa, LecturaMedicionLecturasDeMas lectura, DateTime medidoEl)
        {
            lectura = lectura ?? new LecturaMedicionLecturasDeMas();
            var casos = new List<CasoLecturaDeMasDTO>();
            foreach (SospechosoLecturaDeMas s in lectura.Sospechosos ?? new List<SospechosoLecturaDeMas>())
            {
                string tipo = s.TipoOrigen?.Trim().ToUpperInvariant();
                bool esPicking = tipo == "PICK";
                List<LecturaSospechosaDeMas> suyas = (lectura.Lecturas ?? new List<LecturaSospechosaDeMas>())
                    .Where(l => string.Equals(l.TipoOrigen?.Trim(), tipo, StringComparison.OrdinalIgnoreCase) && l.NumeroOrigen == s.NumeroOrigen
                        && Clave(l.Producto) == Clave(s.Producto))
                    .ToList();
                List<LecturaSospechosaDeMas> positivas = suyas.Where(l => l.Cantidad > 0).ToList();
                List<string> personas = positivas.Select(l => Persona(l.Usuario)).Where(p => p != null)
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
                int dispositivos = positivas.Select(l => l.Dispositivo?.Trim()).Where(d => !string.IsNullOrEmpty(d))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count();
                LecturaSospechosaDeMas masTarde = positivas.OrderByDescending(l => (l.FechaRegistro - l.FechaEscaneo).TotalSeconds).FirstOrDefault();

                var caso = new CasoLecturaDeMasDTO
                {
                    Empresa = empresa,
                    TipoOrigen = tipo,
                    NumeroOrigen = s.NumeroOrigen,
                    Producto = s.Producto?.Trim(),
                    Descripcion = s.Descripcion?.Trim(),
                    FechaPrimeraLectura = s.FechaPrimeraLectura,
                    Esperado = s.Esperado,
                    Cogidas = s.Cogidas,
                    Faltas = s.Faltas,
                    Usuarios = Nombres(personas),
                    Personas = personas.Count,
                    Dispositivos = dispositivos,
                    RetrasoMaximoSegundos = masTarde == null ? (int?)null : (int)Math.Max(0, Math.Round((masTarde.FechaRegistro - masTarde.FechaEscaneo).TotalSeconds)),
                    SubioTarde = masTarde == null ? null : Persona(masTarde.Usuario),
                    MedidoEl = medidoEl
                };

                int esperado = Math.Max(0, s.Esperado ?? 0);
                caso.DeMas = Math.Max(0, s.Cogidas - esperado);
                if (esperado <= 0)
                {
                    caso.Clase = ClasesLecturaDeMas.DESCARTADO;
                    caso.MotivoDescarte = esPicking ? MotivosDescarteLecturaDeMas.FUERA_DEL_PICKING : MotivosDescarteLecturaDeMas.FUERA_DE_LA_REPOSICION;
                    casos.Add(caso);
                    continue;
                }
                if (s.EsperadoAlLeer.HasValue && s.EsperadoAlLeer.Value > esperado)
                {
                    int sobreLoDeEntonces = s.Cogidas - s.EsperadoAlLeer.Value;
                    if (sobreLoDeEntonces <= 0)
                    {
                        caso.Clase = ClasesLecturaDeMas.DESCARTADO;
                        caso.MotivoDescarte = MotivosDescarteLecturaDeMas.ESPERADO_CAMBIADO;
                        casos.Add(caso);
                        continue;
                    }
                    caso.DeMas = sobreLoDeEntonces;
                }

                bool carrera = personas.Count >= 2 || dispositivos >= 2;
                caso.Clase = carrera ? ClasesLecturaDeMas.CARRERA : ClasesLecturaDeMas.UN_SOLO_DISPOSITIVO;
                if (carrera)
                {
                    caso.SegundosEntreLecturas = SegundosEntreLecturas(positivas);
                }

                if (esPicking)
                {
                    List<PackingSospechosoDeMas> packing = (lectura.Packing ?? new List<PackingSospechosoDeMas>())
                        .Where(p => p.Picking == s.NumeroOrigen && Clave(p.Producto) == Clave(s.Producto)).ToList();
                    if (packing.Count == 0 || packing.Sum(p => Math.Abs(p.Metidas) + Math.Abs(p.Faltas)) == 0)
                    {
                        caso.Despues = DespuesLecturaDeMas.SIN_PACKING;
                    }
                    else
                    {
                        int metidas = packing.Sum(p => p.Metidas);
                        int sale = Math.Max(esperado, s.Servido ?? 0);
                        if (metidas > sale)
                        {
                            caso.Despues = DespuesLecturaDeMas.SALIO_DE_MAS;
                            caso.UnidadesDespues = metidas - sale;
                        }
                        else
                        {
                            caso.Despues = DespuesLecturaDeMas.CORREGIDO_EN_PACKING;
                        }
                    }
                }
                else if (!lectura.HayDiferencias)
                {
                    caso.Despues = DespuesLecturaDeMas.SIN_DATOS_TIENDA;
                }
                else
                {
                    DiferenciaReposicionDeMas sobra = (lectura.Diferencias ?? new List<DiferenciaReposicionDeMas>())
                        .FirstOrDefault(d => d.Traspaso == s.NumeroOrigen && Clave(d.Producto) == Clave(s.Producto) && d.Diferencia > 0);
                    caso.Despues = sobra == null ? DespuesLecturaDeMas.SIN_SOBRA_APUNTADA : DespuesLecturaDeMas.SOBRA_EN_TIENDA;
                    caso.UnidadesDespues = sobra?.Diferencia;
                }
                casos.Add(caso);
            }
            return casos;
        }

        /// <summary>Los segundos entre las dos lecturas más cercanas de personas (o dispositivos) distintos. Null si no hay dos distintos.</summary>
        internal static int? SegundosEntreLecturas(List<LecturaSospechosaDeMas> positivas)
        {
            double? minimo = null;
            for (int i = 0; i < positivas.Count; i++)
            {
                for (int j = i + 1; j < positivas.Count; j++)
                {
                    if (!Distintas(positivas[i], positivas[j]))
                    {
                        continue;
                    }
                    double segundos = Math.Abs((positivas[i].FechaEscaneo - positivas[j].FechaEscaneo).TotalSeconds);
                    minimo = minimo.HasValue ? Math.Min(minimo.Value, segundos) : segundos;
                }
            }
            return minimo.HasValue ? (int?)(int)Math.Round(minimo.Value) : null;
        }

        private static bool Distintas(LecturaSospechosaDeMas a, LecturaSospechosaDeMas b)
        {
            string pa = Persona(a.Usuario), pb = Persona(b.Usuario);
            if (pa != null && pb != null && !string.Equals(pa, pb, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            string da = a.Dispositivo?.Trim(), db = b.Dispositivo?.Trim();
            return !string.IsNullOrEmpty(da) && !string.IsNullOrEmpty(db) && !string.Equals(da, db, StringComparison.OrdinalIgnoreCase);
        }

        public static ResumenLecturasDeMasDTO Resumir(IEnumerable<CasoLecturaDeMasDTO> casos)
        {
            List<CasoLecturaDeMasDTO> lista = (casos ?? Enumerable.Empty<CasoLecturaDeMasDTO>()).ToList();
            List<CasoLecturaDeMasDTO> descartados = lista.Where(c => c.Clase == ClasesLecturaDeMas.DESCARTADO).ToList();
            return new ResumenLecturasDeMasDTO
            {
                Carrera = Grupo(lista.Where(c => c.Clase == ClasesLecturaDeMas.CARRERA)),
                UnSoloDispositivo = Grupo(lista.Where(c => c.Clase == ClasesLecturaDeMas.UN_SOLO_DISPOSITIVO)),
                Descartados = descartados.Count,
                DescartadosPorMotivo = descartados.GroupBy(c => c.MotivoDescarte ?? "(sin motivo)").OrderBy(g => g.Key, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.Count())
            };
        }

        private static GrupoLecturasDeMasDTO Grupo(IEnumerable<CasoLecturaDeMasDTO> casos)
        {
            List<CasoLecturaDeMasDTO> lista = casos.ToList();
            return new GrupoLecturasDeMasDTO
            {
                Casos = lista.Count,
                Unidades = lista.Sum(c => c.DeMas),
                Pickings = lista.Where(c => c.TipoOrigen == "PICK").Select(c => c.NumeroOrigen).Distinct().Count(),
                Reposiciones = lista.Where(c => c.TipoOrigen == "REPO").Select(c => c.NumeroOrigen).Distinct().Count(),
                Despues = lista.GroupBy(c => c.Despues ?? "(sin saber)").OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count())
            };
        }

        /// <summary>Una línea para ELMAH o el correo: «Carreras: 3 (5 unidades; 1 salió de más). Un solo dispositivo: 1. Descartados: 4.»</summary>
        public static string Frase(ResumenLecturasDeMasDTO r)
        {
            int salio = r.Carrera.Despues.TryGetValue(DespuesLecturaDeMas.SALIO_DE_MAS, out int s) ? s : 0;
            int sobra = r.Carrera.Despues.TryGetValue(DespuesLecturaDeMas.SOBRA_EN_TIENDA, out int t) ? t : 0;
            return $"Carreras de dos PDA: {r.Carrera.Casos} ({r.Carrera.Unidades} unidades; {salio} salieron de más en el packing; {sobra} llegaron de más a la tienda). " +
                $"Un solo dispositivo: {r.UnSoloDispositivo.Casos} ({r.UnSoloDispositivo.Unidades} unidades). Descartados: {r.Descartados}.";
        }

        internal static string Persona(string usuario)
        {
            string limpio = UsuarioAuditoriaHelper.SinDominio(usuario);
            return string.IsNullOrWhiteSpace(limpio) ? null : limpio.Trim();
        }

        private static string Nombres(List<string> nombres) =>
            nombres.Count == 0 ? null : (nombres.Count == 1 ? nombres[0] : string.Join(", ", nombres.Take(nombres.Count - 1)) + " y " + nombres.Last());
    }
}
