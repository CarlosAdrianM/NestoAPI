using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Sincronizacion
{
    /// <summary>
    /// NestoAPI#700 corte 1 (Carlos 03/12/26): los cursos «simples» (se paga el precio y se asiste: sin evento, sin modalidades, exentos de
    /// IVA, sin foto) que SÍ van a la tienda aunque sean productos ficticios. Lista EXPLÍCITA de referencias: ParametrosUsuario empresa 1,
    /// «(defecto)», <see cref="CLAVE"/>, separadas por comas. Sin fila o vacía, ninguno (como antes: en la tienda hay 67 fichas 900xx que
    /// empezarían a pisarse si se abriera a todo el grupo CUR). Caché de 5 minutos; si no se puede leer, la última lista leída (o ninguna).
    /// </summary>
    public static class ListaCursosPublicablesTienda
    {
        public const string CLAVE = "Tienda.CursosPublicables";
        public const string GRUPO_CURSOS = "CUR";
        internal const string USUARIO_DEFECTO = "(defecto)";
        internal static readonly TimeSpan DURACION = TimeSpan.FromMinutes(5);

        /// <summary>Para los tests (null = ParametrosUsuario).</summary>
        internal static Func<string> Sustituto { get; set; }

        private static readonly object cerrojo = new object();
        private static HashSet<string> enCache;
        private static DateTime leidaUtc;

        /// <summary>«90079, 90080 ;90081» → {90079, 90080, 90081}. Vacía o null, ninguna.</summary>
        public static HashSet<string> Interpretar(string valor)
        {
            return new HashSet<string>((valor ?? string.Empty)
                .Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(r => r.Trim())
                .Where(r => r.Length > 0), StringComparer.OrdinalIgnoreCase);
        }

        public static bool EsCurso(string grupo) => string.Equals(grupo?.Trim(), GRUPO_CURSOS, StringComparison.OrdinalIgnoreCase);

        public static bool Contiene(string producto)
        {
            string limpio = producto?.Trim();
            return !string.IsNullOrEmpty(limpio) && Actual().Contains(limpio);
        }

        private static HashSet<string> Actual()
        {
            if (Sustituto != null)
            {
                return Interpretar(Sustituto());
            }
            lock (cerrojo)
            {
                if (enCache != null && DateTime.UtcNow - leidaUtc < DURACION)
                {
                    return enCache;
                }
                try
                {
                    enCache = Interpretar(new LectorParametrosUsuario().LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, USUARIO_DEFECTO, CLAVE));
                }
                catch
                {
                    enCache = enCache ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                }
                leidaUtc = DateTime.UtcNow;
                return enCache;
            }
        }

        /// <summary>Solo para tests.</summary>
        internal static void Olvidar()
        {
            lock (cerrojo)
            {
                enCache = null;
            }
        }
    }

    /// <summary>
    /// NestoAPI#700 corte 1: el precio de un curso de la lista en el mensaje de producto. Regla pura.
    /// <para>El módulo de la tienda (nestosync 1.24.0) escribe SIN condiciones lo que llegue en PrecioPublicoFinal (también un -1 o un 0) y con
    /// PrecioProfesional pone una fila de precio fija para el grupo de profesionales: el 27/08/26 unos mensajes de cursos la dejaron al 70 %
    /// y hubo que borrarla a mano. En un curso el profesional paga lo mismo que el público, y es exento: el precio va SIN IVA añadido.</para>
    /// <para>El precio: el fijado en la ficha de tienda (PrestashopProductos.PVP_IVA_Incluido &gt; 0, con visto bueno, como cualquier precio
    /// fijo, #411); si no lo hay (NULL, el -1 de «mismo que el profesional», 0 o sin visto bueno), el PVP de Productos si es &gt; 0. Sin ninguno
    /// de los dos, null: el curso no se publica.</para>
    /// </summary>
    public static class ReglaPrecioCursoTienda
    {
        public const string IVA_EXENTO = "EX";

        public static decimal? Precio(decimal? precioFichaTienda, bool? vistoBueno, decimal? pvp)
        {
            decimal? fijo = ProductoDTO.ResolverPrecioPublicoFinal(precioFichaTienda, vistoBueno);
            if (fijo.HasValue)
            {
                return fijo.Value;
            }
            return pvp > 0 ? pvp : null;
        }

        public static bool EsExento(string ivaRepercutido) => string.Equals(ivaRepercutido?.Trim(), IVA_EXENTO, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Deja el DTO de un curso como lo tiene que recibir la tienda: los dos precios iguales al del curso, IVA 0 % (exento) y sin
        /// descuentos por audiencia (ni de profesional ni de público: un curso no lleva descuento de tarifa).
        /// </summary>
        public static void Aplicar(ProductoDTO dto, decimal precio)
        {
            if (dto == null)
            {
                return;
            }
            dto.PrecioProfesional = precio;
            dto.PrecioPublicoFinal = precio;
            dto.PorcentajeIva = 0;
            dto.DescuentoPorcentajeProfesional = null;
            dto.DescuentoPorcentajePublico = null;
        }
    }
}
