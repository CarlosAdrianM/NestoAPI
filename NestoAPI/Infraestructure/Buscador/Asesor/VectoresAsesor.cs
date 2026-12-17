using Hangfire;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    /// <summary>Un vector que hay que (re)calcular: el texto del que sale y su huella.</summary>
    public class VectorPendienteAsesor
    {
        public string Tipo { get; set; }
        public string Clave { get; set; }
        public string Texto { get; set; }
        public string Huella { get; set; }
    }

    public class ResultadoVectoresAsesorDTO
    {
        public bool Ensayo { get; set; }
        public int ProductosPendientes { get; set; }
        public int CriteriosPendientes { get; set; }
        /// <summary>Caracteres que se mandarían (para hacerse una idea del coste).</summary>
        public long Caracteres { get; set; }
        public int Calculados { get; set; }
        public int Tokens { get; set; }
        public decimal Coste { get; set; }
        public string Trabajo { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>LA REGLA (pura) de qué vectores faltan: los que no están, los de otro modelo y los cuyo texto ha cambiado (otra huella).</summary>
    public static class ReglaVectoresAsesor
    {
        public const int TANDA = 100;

        public static string Huella(string texto)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(texto ?? string.Empty));
                StringBuilder sb = new StringBuilder(64);
                foreach (byte b in h)
                {
                    sb.Append(b.ToString("x2"));
                }
                return sb.ToString();
            }
        }

        public static List<VectorPendienteAsesor> Pendientes(DatosCatalogoAsesor datos, IEnumerable<HuellaVectorAsesor> existentes, string modelo)
        {
            Dictionary<string, HuellaVectorAsesor> hay = (existentes ?? Enumerable.Empty<HuellaVectorAsesor>())
                .GroupBy(h => CatalogoAsesor.ClaveVector(h.Tipo, h.Clave))
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            List<VectorPendienteAsesor> pendientes = new List<VectorPendienteAsesor>();
            void Mirar(string tipo, string clave, string texto)
            {
                string huella = Huella(texto);
                if (!hay.TryGetValue(CatalogoAsesor.ClaveVector(tipo, clave), out HuellaVectorAsesor h) || h.Huella != huella || h.Modelo != modelo)
                {
                    pendientes.Add(new VectorPendienteAsesor { Tipo = tipo, Clave = clave, Texto = texto, Huella = huella });
                }
            }
            foreach (ProductoAsesor p in datos?.Productos ?? new List<ProductoAsesor>())
            {
                Mirar(TiposVectorAsesor.PRODUCTO, p.Producto, BuscadorAsesor.TextoProducto(p));
            }
            foreach (CriterioAsesor c in datos?.Criterios ?? new List<CriterioAsesor>())
            {
                Mirar(TiposVectorAsesor.CRITERIO, c.Clave, BuscadorAsesor.TextoCriterio(c.Datos));
            }
            return pendientes;
        }
    }

    /// <summary>Recalcula los vectores que falten, en tandas de 100, guardando cada tanda (idempotente: si se corta, se sigue por donde iba).</summary>
    public class ServicioVectoresAsesor
    {
        private static int enMarcha;
        private readonly IRepositorioAsesor repositorio;
        private readonly IClienteIaAsesor ia;
        private readonly IProveedorCatalogoAsesor catalogo;

        public ServicioVectoresAsesor(IRepositorioAsesor repositorio, IClienteIaAsesor ia, IProveedorCatalogoAsesor catalogo)
        {
            this.repositorio = repositorio;
            this.ia = ia;
            this.catalogo = catalogo;
        }

        public static bool EnMarcha => Volatile.Read(ref enMarcha) == 1;

        public async Task<ResultadoVectoresAsesorDTO> CalcularPendientesAsync()
        {
            DatosCatalogoAsesor datos = await repositorio.LeerDatosCatalogoAsync().ConfigureAwait(false);
            List<HuellaVectorAsesor> huellas = await repositorio.LeerHuellasVectoresAsync().ConfigureAwait(false);
            List<VectorPendienteAsesor> pendientes = ReglaVectoresAsesor.Pendientes(datos, huellas, PreciosIaAsesor.MODELO_EMBEDDINGS);
            return Resumen(pendientes, true);
        }

        private static ResultadoVectoresAsesorDTO Resumen(List<VectorPendienteAsesor> pendientes, bool ensayo) => new ResultadoVectoresAsesorDTO
        {
            Ensayo = ensayo,
            ProductosPendientes = pendientes.Count(p => p.Tipo == TiposVectorAsesor.PRODUCTO),
            CriteriosPendientes = pendientes.Count(p => p.Tipo == TiposVectorAsesor.CRITERIO),
            Caracteres = pendientes.Sum(p => (long)p.Texto.Length)
        };

        public async Task<ResultadoVectoresAsesorDTO> RecalcularAsync()
        {
            if (Interlocked.CompareExchange(ref enMarcha, 1, 0) != 0)
            {
                return new ResultadoVectoresAsesorDTO { Mensaje = "Ya se están recalculando los vectores." };
            }
            try
            {
                DatosCatalogoAsesor datos = await repositorio.LeerDatosCatalogoAsync().ConfigureAwait(false);
                List<HuellaVectorAsesor> huellas = await repositorio.LeerHuellasVectoresAsync().ConfigureAwait(false);
                List<VectorPendienteAsesor> pendientes = ReglaVectoresAsesor.Pendientes(datos, huellas, PreciosIaAsesor.MODELO_EMBEDDINGS);
                ResultadoVectoresAsesorDTO r = Resumen(pendientes, false);
                for (int i = 0; i < pendientes.Count; i += ReglaVectoresAsesor.TANDA)
                {
                    List<VectorPendienteAsesor> tanda = pendientes.Skip(i).Take(ReglaVectoresAsesor.TANDA).ToList();
                    RespuestaEmbeddingsIa e = await ia.EmbeddingsAsync(PreciosIaAsesor.MODELO_EMBEDDINGS, tanda.Select(t => t.Texto).ToList()).ConfigureAwait(false);
                    await repositorio.GuardarVectoresAsync(tanda.Select((t, k) => new VectorAsesor
                    {
                        Tipo = t.Tipo,
                        Clave = t.Clave,
                        Huella = t.Huella,
                        Modelo = PreciosIaAsesor.MODELO_EMBEDDINGS,
                        Vector = e.Vectores[k]
                    }).ToList()).ConfigureAwait(false);
                    r.Calculados += tanda.Count;
                    r.Tokens += e.Tokens;
                    r.Coste += PreciosIaAsesor.Embeddings(e.Tokens);
                }
                if (r.Calculados > 0)
                {
                    catalogo?.Invalidar();
                }
                r.Mensaje = $"Vectores calculados: {r.Calculados}.";
                return r;
            }
            finally
            {
                Volatile.Write(ref enMarcha, 0);
            }
        }
    }

    /// <summary>Lanza el recálculo por Hangfire (sustituible en los tests).</summary>
    public interface IProgramadorAsesor
    {
        string EncolarVectores(string usuario);
    }

    public class ProgramadorAsesorHangfire : IProgramadorAsesor
    {
        public string EncolarVectores(string usuario) => BackgroundJob.Enqueue(() => AsesorJobsService.RecalcularVectores(usuario));
    }

    public static class AsesorJobsService
    {
        /// <summary>Sin dos a la vez (también entre servidores de Hangfire) y sin reintentos automáticos: se vuelve a lanzar a mano.</summary>
        [AutomaticRetry(Attempts = 0, OnAttemptsExceeded = AttemptsExceededAction.Fail)]
        [DisableConcurrentExecution(timeoutInSeconds: 3600)]
        public static void RecalcularVectores(string usuario)
        {
            try
            {
                ServicioVectoresAsesor servicio = new ServicioVectoresAsesor(RepositorioAsesorSql.DesdeConfiguracion(), new ClienteIaAsesorOpenAI(), ProveedorCatalogoAsesor.Instancia);
                ResultadoVectoresAsesorDTO r = Task.Run(() => servicio.RecalcularAsync()).GetAwaiter().GetResult();
                System.Diagnostics.Trace.TraceInformation($"[Buscador asesor] {r.Mensaje} Tokens: {r.Tokens}. Coste: {r.Coste} USD. Pedido por {usuario}.");
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Buscador asesor] Error al recalcular los vectores (pedido por {usuario}): {ex.Message}", ex), "Sistema (asesor)");
                throw;
            }
        }
    }
}
