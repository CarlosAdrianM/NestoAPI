using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Sincronizacion.ProductosPublicados
{
    /// <summary>Envíos de un motivo o de un Source en un día.</summary>
    public class CuentaEnviosProductosDTO
    {
        public string Clave { get; set; }
        public int Enviados { get; set; }
        public int Omitidos { get; set; }
        /// <summary>Idénticos a lo último enviado (salieran o no): lo que la huella encendida ahorra.</summary>
        public int Identicos { get; set; }
    }

    public class DiaEnviosProductosDTO
    {
        public DateTime Fecha { get; set; }
        /// <summary>Mensajes de producto que han pasado por el punto único (enviados + omitidos).</summary>
        public int Mensajes { get; set; }
        public int Enviados { get; set; }
        public int Omitidos { get; set; }
        /// <summary>Idénticos (en sombra salieron; encendida, no): lo que se ahorra o se habría ahorrado.</summary>
        public int Identicos { get; set; }
        /// <summary>Idénticos que salieron por la red de seguridad (7 / 3 días).</summary>
        public int RedSeguridad { get; set; }
        public int Forzados { get; set; }
        public int Cambios { get; set; }
        public int Nuevos { get; set; }
        /// <summary>Identicos / Mensajes, en %, con un decimal.</summary>
        public decimal PorcentajeIdenticos { get; set; }
        public List<CuentaEnviosProductosDTO> PorSource { get; set; } = new List<CuentaEnviosProductosDTO>();
    }

    /// <summary>GET api/ProductosPublicados/Resumen: para decidir cuándo encender la huella.</summary>
    public class ResumenEnviosProductosDTO
    {
        public string Modo { get; set; }
        public int DiasRedSeguridad { get; set; }
        public int DiasRedSeguridadBajaOStock { get; set; }
        /// <summary>False si falta Scripts/Sync_ProductosPublicados.sql (todo funciona como antes y no se cuenta nada).</summary>
        public bool HayTablas { get; set; }
        public DateTime Desde { get; set; }
        public DateTime Hasta { get; set; }
        public int Mensajes { get; set; }
        public int Enviados { get; set; }
        public int Omitidos { get; set; }
        public int Identicos { get; set; }
        public decimal PorcentajeIdenticos { get; set; }
        public List<DiaEnviosProductosDTO> Dias { get; set; } = new List<DiaEnviosProductosDTO>();
        /// <summary>Lo contado en memoria y aún sin volcar a la BD (ya va sumado en los días).</summary>
        public int SinVolcar { get; set; }
        public string Aviso { get; set; }
    }

    /// <summary>Construye el resumen (pura): lo volcado en la BD más lo que aún está en memoria, por día y por Source.</summary>
    public static class ResumenEnviosProductos
    {
        public const string AVISO_SIN_TABLAS = "Falta lanzar Scripts/Sync_ProductosPublicados.sql: sin las tablas, la huella no se calcula y se manda todo como antes.";
        public const string AVISO_APAGADO = "La huella está apagada (Tienda.HuellaProductos = Apagado): se manda todo y no se cuenta nada.";

        public static ResumenEnviosProductosDTO Construir(IEnumerable<FilaResumenEnviosProductos> volcadas, IEnumerable<FilaResumenEnviosProductos> enMemoria,
            ConfiguracionHuellaProductos configuracion, bool hayTablas, DateTime desde, DateTime hasta)
        {
            ConfiguracionHuellaProductos c = configuracion ?? ConfiguracionHuellaProductos.PorDefecto();
            List<FilaResumenEnviosProductos> memoria = (enMemoria ?? Enumerable.Empty<FilaResumenEnviosProductos>())
                .Where(f => f != null && f.Fecha.Date >= desde.Date && f.Fecha.Date <= hasta.Date).ToList();
            List<FilaResumenEnviosProductos> todas = (volcadas ?? Enumerable.Empty<FilaResumenEnviosProductos>()).Where(f => f != null).Concat(memoria).ToList();

            ResumenEnviosProductosDTO resumen = new ResumenEnviosProductosDTO
            {
                Modo = c.Modo.ToString(),
                DiasRedSeguridad = c.DiasRedSeguridad,
                DiasRedSeguridadBajaOStock = c.DiasRedSeguridadBajaOStock,
                HayTablas = hayTablas,
                Desde = desde.Date,
                Hasta = hasta.Date,
                SinVolcar = memoria.Sum(f => f.Enviados + f.Omitidos),
                Aviso = !hayTablas ? AVISO_SIN_TABLAS : c.Modo == ModoHuellaProductos.Apagado ? AVISO_APAGADO : null
            };
            foreach (IGrouping<DateTime, FilaResumenEnviosProductos> dia in todas.GroupBy(f => f.Fecha.Date).OrderBy(g => g.Key))
            {
                DiaEnviosProductosDTO d = new DiaEnviosProductosDTO
                {
                    Fecha = dia.Key,
                    Enviados = dia.Sum(f => f.Enviados),
                    Omitidos = dia.Sum(f => f.Omitidos),
                    Identicos = Suma(dia, MotivoEnvioProducto.Identico),
                    RedSeguridad = Suma(dia, MotivoEnvioProducto.RedSeguridad),
                    Forzados = Suma(dia, MotivoEnvioProducto.Forzado),
                    Cambios = Suma(dia, MotivoEnvioProducto.Cambio),
                    Nuevos = Suma(dia, MotivoEnvioProducto.Nuevo),
                    PorSource = dia.GroupBy(f => f.Source ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                        .Select(g => new CuentaEnviosProductosDTO
                        {
                            Clave = g.Key,
                            Enviados = g.Sum(f => f.Enviados),
                            Omitidos = g.Sum(f => f.Omitidos),
                            Identicos = Suma(g, MotivoEnvioProducto.Identico)
                        })
                        .OrderByDescending(x => x.Enviados + x.Omitidos).ThenBy(x => x.Clave, StringComparer.Ordinal)
                        .ToList()
                };
                d.Mensajes = d.Enviados + d.Omitidos;
                d.PorcentajeIdenticos = Porcentaje(d.Identicos, d.Mensajes);
                resumen.Dias.Add(d);
            }
            resumen.Enviados = resumen.Dias.Sum(d => d.Enviados);
            resumen.Omitidos = resumen.Dias.Sum(d => d.Omitidos);
            resumen.Mensajes = resumen.Enviados + resumen.Omitidos;
            resumen.Identicos = resumen.Dias.Sum(d => d.Identicos);
            resumen.PorcentajeIdenticos = Porcentaje(resumen.Identicos, resumen.Mensajes);
            return resumen;
        }

        private static int Suma(IEnumerable<FilaResumenEnviosProductos> filas, MotivoEnvioProducto motivo)
            => filas.Where(f => string.Equals(f.Motivo, motivo.ToString(), StringComparison.OrdinalIgnoreCase)).Sum(f => f.Enviados + f.Omitidos);

        private static decimal Porcentaje(int parte, int total)
            => total == 0 ? 0m : Math.Round(100m * parte / total, 1, MidpointRounding.AwayFromZero);
    }
}
