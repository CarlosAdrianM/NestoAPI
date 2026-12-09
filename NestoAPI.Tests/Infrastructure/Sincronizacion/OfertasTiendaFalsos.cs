using NestoAPI.Infraestructure.Sincronizacion.OfertasTienda;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Tests.Infrastructure.Sincronizacion
{
    /// <summary>NestoAPI#877: la audiencia de las ofertas en memoria (hace lo que el de verdad con la columna, sin base de datos).</summary>
    internal class RepositorioAudienciaOfertaFalso : IRepositorioAudienciaOferta
    {
        public Dictionary<int, byte> Audiencias { get; } = new Dictionary<int, byte>();
        public bool Columna { get; set; } = true;
        public int LecturasTodas { get; private set; }
        public bool GuardoLaOferta { get; private set; }
        public byte? UltimoValor { get; private set; }
        public List<int> Marcadas { get; } = new List<int>();

        public bool HayColumna(NVEntities db) => Columna;

        public Task<Dictionary<int, byte>> LeerTodasAsync(NVEntities db)
        {
            LecturasTodas++;
            return Task.FromResult(Audiencias.Where(a => a.Value != 0).ToDictionary(a => a.Key, a => a.Value));
        }

        public Task<byte> LeerAsync(NVEntities db, int nOrden)
            => Task.FromResult(Audiencias.TryGetValue(nOrden, out byte a) ? a : (byte)0);

        public async Task<byte> GuardarAsync(NVEntities db, Func<Task> guardarOferta, Func<int> nOrden, byte? audiencia)
        {
            await guardarOferta();
            GuardoLaOferta = true;
            UltimoValor = audiencia;
            if (audiencia.HasValue)
            {
                Audiencias[nOrden()] = audiencia.Value;
            }
            return await LeerAsync(db, nOrden());
        }

        public Task<int> MarcarAsync(NVEntities db, IReadOnlyCollection<int> nOrdenes, byte audiencia, string usuario)
        {
            int cambiadas = 0;
            foreach (int id in nOrdenes)
            {
                Marcadas.Add(id);
                if (!Audiencias.TryGetValue(id, out byte a) || a != audiencia)
                {
                    Audiencias[id] = audiencia;
                    cambiadas++;
                }
            }
            return Task.FromResult(cambiadas);
        }
    }

    /// <summary>NestoAPI#877: apunta lo que se programaría en Hangfire.</summary>
    internal class ProgramadorOfertasTiendaFalso : IProgramadorOfertasTienda
    {
        public List<Tuple<string, int, byte, string>> Programadas { get; } = new List<Tuple<string, int, byte, string>>();

        public void Programar(string empresa, int nOrden, byte audienciaAnterior, string usuario)
            => Programadas.Add(Tuple.Create(empresa, nOrden, audienciaAnterior, usuario));
    }

    /// <summary>NestoAPI#877: las ofertas y los productos en memoria; apunta qué productos se piden.</summary>
    internal class FuenteOfertasTiendaFalsa : IFuenteOfertasTienda
    {
        public List<FilaOfertaTienda> Ofertas { get; } = new List<FilaOfertaTienda>();
        public List<ProductoOfertaTienda> ProductosEnBD { get; } = new List<ProductoOfertaTienda>();
        public List<string> FamiliasPedidas { get; } = new List<string>();
        public List<string> ReferenciasPedidas { get; } = new List<string>();
        public int LecturasProductos { get; private set; }

        public Task<List<FilaOfertaTienda>> LeerOfertas(string empresa) => Task.FromResult(Ofertas.ToList());

        public Task<List<ProductoOfertaTienda>> LeerProductos(string empresa, IReadOnlyCollection<string> familias, IReadOnlyCollection<string> referencias)
        {
            LecturasProductos++;
            FamiliasPedidas.AddRange(familias);
            ReferenciasPedidas.AddRange(referencias);
            return Task.FromResult(ProductosEnBD
                .Where(p => (familias.Contains(p.Familia) && p.Estado >= 0) || referencias.Contains(p.Numero))
                .ToList());
        }
    }

    /// <summary>Datos de prueba de las ofertas de la tienda.</summary>
    internal static class DatosOfertasTienda
    {
        public static FilaOfertaTienda Oferta(int id, string producto = null, string familia = null, short n = 6, short m = 1,
            byte audiencia = 1, DateTime? desde = null, DateTime? hasta = null, bool denegar = false, string subGrupo = null,
            string filtro = null, bool acumula = false)
            => new FilaOfertaTienda
            {
                Empresa = "1",
                NOrden = id,
                Numero = producto,
                Familia = familia,
                SubGrupo = subGrupo,
                FiltroProducto = filtro,
                CantidadConPrecio = n,
                CantidadRegalo = m,
                Denegar = denegar,
                FechaDesde = desde,
                FechaHasta = hasta,
                Audiencia = audiencia,
                AcumulaPrecioEspecial = acumula,
                FechaModificacion = new DateTime(2026, 12, 9, 10, 30, 0),
                Usuario = "NUEVAVISION\\Manuel"
            };

        /// <summary>Un producto que la puerta de la tienda deja pasar (vivo, con nombre, PVP y proveedor principal).</summary>
        public static ProductoOfertaTienda Producto(string numero, string familia = "Lisap", string nombre = null, short? estado = 0,
            string subGrupo = "COS", bool ficticio = false, string grupo = "COS")
            => new ProductoOfertaTienda
            {
                Numero = numero,
                Nombre = nombre ?? "PRODUCTO " + numero,
                Familia = familia,
                Grupo = grupo,
                SubGrupo = subGrupo,
                Estado = estado,
                Pvp = 10m,
                Ficticio = ficticio,
                IvaRepercutido = "G21",
                DescripcionFamilia = familia,
                TieneProveedorPrincipalValido = true
            };
    }
}
