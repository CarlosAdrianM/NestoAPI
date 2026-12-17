using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Buscador.Asesor
{
    public interface IProveedorCatalogoAsesor
    {
        /// <summary>El catálogo vigente (lo carga si no hay, si se ha invalidado o si tiene más de una hora).</summary>
        Task<CatalogoAsesor> ObtenerAsync();
        /// <summary>La próxima vez que se use, se vuelve a cargar (tras importar o recalcular vectores).</summary>
        void Invalidar();
        /// <summary>El que hay en memoria, sin cargar nada (null si nunca se cargó).</summary>
        CatalogoAsesor Actual { get; }
    }

    /// <summary>
    /// El catálogo en memoria: se carga una vez, con un solo cargador a la vez, y se invalida al importar o recalcular; caduca a la hora AL
    /// USARLO (sin temporizadores). Mientras se recarga, quien llega usa el anterior. Si una recarga falla, se sigue con el anterior, se
    /// registra en ELMAH y no se reintenta hasta pasados unos minutos. Los vectores no se vuelven a leer si no ha cambiado ninguno.
    /// </summary>
    public class ProveedorCatalogoAsesor : IProveedorCatalogoAsesor
    {
        public static readonly TimeSpan CADUCIDAD = TimeSpan.FromHours(1);
        public static readonly TimeSpan ESPERA_TRAS_FALLO = TimeSpan.FromMinutes(5);

        private static readonly Lazy<ProveedorCatalogoAsesor> instancia = new Lazy<ProveedorCatalogoAsesor>(
            () => new ProveedorCatalogoAsesor(() => RepositorioAsesorSql.DesdeConfiguracion(), () => DateTime.UtcNow,
                ex => ElmahHelper.Log(new Exception("[Buscador asesor] No se ha podido recargar el catálogo; se sigue con el anterior: " + ex.Message, ex), "Sistema (asesor)")));

        /// <summary>El de la aplicación (uno por proceso).</summary>
        public static ProveedorCatalogoAsesor Instancia => instancia.Value;

        private readonly Func<IRepositorioAsesor> repositorio;
        private readonly Func<DateTime> ahoraUtc;
        private readonly Action<Exception> registrar;
        private readonly SemaphoreSlim cargador = new SemaphoreSlim(1, 1);
        private volatile CatalogoAsesor actual;
        private volatile bool invalidado;
        private DateTime noReintentarHastaUtc = DateTime.MinValue;

        public ProveedorCatalogoAsesor(Func<IRepositorioAsesor> repositorio, Func<DateTime> ahoraUtc, Action<Exception> registrar)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.ahoraUtc = ahoraUtc ?? (() => DateTime.UtcNow);
            this.registrar = registrar ?? (_ => { });
        }

        public CatalogoAsesor Actual => actual;

        public void Invalidar()
        {
            invalidado = true;
            noReintentarHastaUtc = DateTime.MinValue;
        }

        private bool Vale(CatalogoAsesor c, DateTime ahora) =>
            c != null && ((!invalidado && ahora - c.CargadoUtc < CADUCIDAD) || ahora < noReintentarHastaUtc);

        public async Task<CatalogoAsesor> ObtenerAsync()
        {
            CatalogoAsesor c = actual;
            if (Vale(c, ahoraUtc()))
            {
                return c;
            }
            if (c != null)
            {
                // Ya hay uno: si otro lo está recargando, se usa el que hay
                if (!await cargador.WaitAsync(0).ConfigureAwait(false))
                {
                    return c;
                }
            }
            else
            {
                await cargador.WaitAsync().ConfigureAwait(false);
            }
            try
            {
                c = actual;
                if (Vale(c, ahoraUtc()))
                {
                    return c;
                }
                invalidado = false;
                try
                {
                    CatalogoAsesor nuevo = await Cargar(c).ConfigureAwait(false);
                    nuevo.CargadoUtc = ahoraUtc();
                    actual = nuevo;
                    return nuevo;
                }
                catch (Exception ex)
                {
                    if (c == null)
                    {
                        if (ex is AsesorSinTablasException)
                        {
                            throw;
                        }
                        registrar(ex);
                        throw new AsesorSinDatosException("No se ha podido cargar el catálogo del asesor. Inténtelo de nuevo en unos minutos.", ex);
                    }
                    registrar(ex);
                    noReintentarHastaUtc = ahoraUtc() + ESPERA_TRAS_FALLO;
                    return c;
                }
            }
            finally
            {
                cargador.Release();
            }
        }

        private async Task<CatalogoAsesor> Cargar(CatalogoAsesor previo)
        {
            IRepositorioAsesor repo = repositorio();
            DatosCatalogoAsesor datos = await repo.LeerDatosCatalogoAsync().ConfigureAwait(false);
            List<HuellaVectorAsesor> huellas = await repo.LeerHuellasVectoresAsync().ConfigureAwait(false);
            IEnumerable<VectorAsesor> vectores = MismosVectores(previo, huellas)
                ? previo.VectoresPorClave.Values
                : await repo.LeerVectoresAsync().ConfigureAwait(false);
            return CatalogoAsesor.Construir(datos, vectores);
        }

        /// <summary>¿Son los mismos vectores que ya hay en memoria (misma clave, huella y modelo)? Entonces no se vuelven a leer.</summary>
        internal static bool MismosVectores(CatalogoAsesor previo, IReadOnlyCollection<HuellaVectorAsesor> huellas)
        {
            if (previo?.VectoresPorClave == null || huellas == null || previo.VectoresPorClave.Count != huellas.Count)
            {
                return false;
            }
            return huellas.All(h => previo.VectoresPorClave.TryGetValue(CatalogoAsesor.ClaveVector(h.Tipo, h.Clave), out VectorAsesor v)
                && v.Huella == h.Huella && v.Modelo == h.Modelo);
        }
    }
}
