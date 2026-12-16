using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Linq;

namespace NestoAPI.Infraestructure.Facturas.RestoAlContado
{
    /// <summary>Lo que lee y escribe el resto al contado (sustituible en los tests).</summary>
    public interface IRepositorioRestoAlContado
    {
        /// <summary>ParametrosUsuario «(defecto)» <see cref="ReglaRestoAlContado.CLAVE_INTERRUPTOR"/> = «1». Sin fila o sin poder leer: apagado.</summary>
        bool InterruptorEncendido();
        /// <summary>Existe dbo.PedidosVentaRestoAlContado. Sin ella no se pregunta ni se aplica nada: todo como hoy.</summary>
        bool PuedeGuardarAceptaciones();
        /// <summary>Nº de plazos de esos plazos y desde qué importe los admite la ficha del contacto de cobro.</summary>
        CondicionRestoAlContado LeerCondicion(string empresa, string cliente, string contactoCobro, string plazos);
        /// <summary>La aceptación del pedido (null si no hay o no existe la tabla). Por número de pedido, que es único en todas las empresas.</summary>
        AceptacionRestoAlContado LeerAceptacion(string empresa, int pedido);
        void GuardarAceptacion(AceptacionRestoAlContado aceptacion);
        /// <summary>Lo que hay en el pedido EN LA BD al facturar.</summary>
        SituacionPedidoRestoAlContado LeerSituacion(string empresa, int pedido);
        /// <summary>
        /// Cambia SOLO PlazosPago de la cabecera y deja MantenerJunto y ModoFacturacion como estaban antes del UPDATE (el bloque de plazos de
        /// trgCabPedidoVtaUpd puede tocarlos; trgCabPedidoVtaModoFacturacion no actúa si se escriben los dos a la vez). Mismo lote.
        /// </summary>
        void CambiarPlazosConservandoModo(string empresa, int pedido, string plazos);
    }

    /// <summary>
    /// Carlos 15/12/26: la implementación con la BD de verdad. La aceptación va en dbo.PedidosVentaRestoAlContado, fuera del EDMX
    /// (Scripts/RestoAlContado_PedidosVentaRestoAlContado.sql, sin lanzar). Usa la conexión del contexto que factura (el mismo que llama a
    /// prdCrearFacturaVta), así que el cambio de plazos se une a la transacción que haya.
    /// </summary>
    public class RepositorioRestoAlContadoSql : IRepositorioRestoAlContado
    {
        public const string TABLA = "PedidosVentaRestoAlContado";
        private static readonly TimeSpan DURACION_CACHE_INTERRUPTOR = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan DURACION_CACHE_TABLA = TimeSpan.FromMinutes(5);
        private static readonly object cerrojo = new object();
        private static bool? interruptor;
        private static DateTime interruptorLeidoUtc;
        private static bool? tablaExiste;
        private static DateTime tablaLeidaUtc;

        /// <summary>Solo tests: sustituye la lectura del interruptor.</summary>
        internal static Func<bool> InterruptorSustituto { get; set; }

        internal const string SQL_EXISTE_TABLA = "SELECT CAST(CASE WHEN OBJECT_ID('dbo.PedidosVentaRestoAlContado', 'U') IS NULL THEN 0 ELSE 1 END AS bit)";

        internal const string SQL_LEER_ACEPTACION = @"
SELECT TOP 1 RTRIM(Empresa) AS Empresa, Pedido, RTRIM(PlazosPago) AS PlazosPago, ImporteMinimo, Usuario, Fecha
FROM dbo.PedidosVentaRestoAlContado WITH (NOLOCK)
WHERE Pedido = @Pedido
ORDER BY Fecha DESC";

        internal const string SQL_GUARDAR_ACEPTACION = @"
MERGE dbo.PedidosVentaRestoAlContado WITH (HOLDLOCK) AS d
USING (SELECT @Empresa AS Empresa, @Pedido AS Pedido) AS o ON d.Empresa = o.Empresa AND d.Pedido = o.Pedido
WHEN MATCHED THEN UPDATE SET PlazosPago = @PlazosPago, ImporteMinimo = @ImporteMinimo, Usuario = @Usuario, Fecha = GETDATE()
WHEN NOT MATCHED THEN INSERT (Empresa, Pedido, PlazosPago, ImporteMinimo, Usuario, Fecha) VALUES (@Empresa, @Pedido, @PlazosPago, @ImporteMinimo, @Usuario, GETDATE());";

        internal const string SQL_SITUACION = @"
SELECT
    CAST(ISNULL(SUM(CASE WHEN l.Estado = 2 THEN l.Total ELSE 0 END), 0) AS decimal(19, 4)) AS TotalQueSeFactura,
    CAST(ISNULL(SUM(CASE WHEN l.Estado BETWEEN -1 AND 1 THEN l.Total ELSE 0 END), 0) AS decimal(19, 4)) AS TotalPendiente,
    CAST(CASE WHEN SUM(CASE WHEN l.Estado = 4 THEN 1 ELSE 0 END) > 0 THEN 1 ELSE 0 END AS bit) AS HayFacturadoAntes,
    CAST(CASE WHEN EXISTS (SELECT 1 FROM dbo.EfectosPedidoVenta e WHERE e.Empresa = @Empresa AND e.Pedido = @Pedido) THEN 1 ELSE 0 END AS bit) AS HayEfectosAMano
FROM dbo.LinPedidoVta l
WHERE l.Empresa = @Empresa AND l.[Número] = @Pedido";

        /// <summary>
        /// Solo PlazosPago en el SET; después MantenerJunto y ModoFacturacion vuelven a lo que había (los dos a la vez: el disparador del modo
        /// no actúa), solo si el de los plazos los ha cambiado.
        /// </summary>
        internal const string SQL_CAMBIAR_PLAZOS = @"
DECLARE @MantenerJunto bit, @ModoFacturacion tinyint;
SELECT @MantenerJunto = MantenerJunto, @ModoFacturacion = ModoFacturacion FROM dbo.CabPedidoVta WITH (UPDLOCK) WHERE Empresa = @Empresa AND [Número] = @Pedido;
UPDATE dbo.CabPedidoVta SET PlazosPago = @PlazosPago WHERE Empresa = @Empresa AND [Número] = @Pedido;
UPDATE dbo.CabPedidoVta SET MantenerJunto = @MantenerJunto, ModoFacturacion = @ModoFacturacion
WHERE Empresa = @Empresa AND [Número] = @Pedido
  AND (MantenerJunto <> @MantenerJunto OR ISNULL(ModoFacturacion, 255) <> ISNULL(@ModoFacturacion, 255));";

        private readonly NVEntities db;

        public RepositorioRestoAlContadoSql(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public bool InterruptorEncendido()
        {
            if (InterruptorSustituto != null)
            {
                return InterruptorSustituto();
            }
            lock (cerrojo)
            {
                if (interruptor.HasValue && DateTime.UtcNow - interruptorLeidoUtc < DURACION_CACHE_INTERRUPTOR)
                {
                    return interruptor.Value;
                }
                try
                {
                    interruptor = ReglaRestoAlContado.InterpretarInterruptor(new LectorParametrosUsuario()
                        .LeerParametroSinDefecto(Constantes.Empresas.EMPRESA_POR_DEFECTO, "(defecto)", ReglaRestoAlContado.CLAVE_INTERRUPTOR));
                }
                catch
                {
                    interruptor = false;
                }
                interruptorLeidoUtc = DateTime.UtcNow;
                return interruptor.Value;
            }
        }

        public bool PuedeGuardarAceptaciones()
        {
            lock (cerrojo)
            {
                if (tablaExiste.HasValue && DateTime.UtcNow - tablaLeidaUtc < DURACION_CACHE_TABLA)
                {
                    return tablaExiste.Value;
                }
            }
            bool existe = db.Database.SqlQuery<bool>(SQL_EXISTE_TABLA).FirstOrDefault();
            lock (cerrojo)
            {
                tablaExiste = existe;
                tablaLeidaUtc = DateTime.UtcNow;
            }
            return existe;
        }

        public CondicionRestoAlContado LeerCondicion(string empresa, string cliente, string contactoCobro, string plazos)
        {
            string emp = (empresa ?? string.Empty).Trim();
            string cli = (cliente ?? string.Empty).Trim();
            string con = (contactoCobro ?? string.Empty).Trim();
            string pla = (plazos ?? string.Empty).Trim();
            // Where + ToList: los filtros van en SQL, que ignora el relleno de los char.
            int numeroPlazos = db.PlazosPago.AsNoTracking()
                .Where(p => p.Empresa == emp && p.Número == pla)
                .Select(p => (int)p.Nº_Plazos)
                .ToList()
                .FirstOrDefault();
            List<CondicionPlazosFicha> ficha = db.CondPagoClientes.AsNoTracking()
                .Where(c => c.Empresa == emp && c.Nº_Cliente == cli && c.Contacto == con && c.PlazosPago == pla)
                .Select(c => new CondicionPlazosFicha { PlazosPago = c.PlazosPago, ImporteMinimo = c.ImporteMínimo })
                .ToList();
            return new CondicionRestoAlContado { NumeroPlazos = numeroPlazos, ImporteMinimo = ReglaRestoAlContado.ImporteMinimo(ficha, pla) };
        }

        public AceptacionRestoAlContado LeerAceptacion(string empresa, int pedido)
        {
            if (!PuedeGuardarAceptaciones())
            {
                return null;
            }
            return db.Database.SqlQuery<AceptacionRestoAlContado>(SQL_LEER_ACEPTACION, new SqlParameter("@Pedido", pedido)).FirstOrDefault();
        }

        public void GuardarAceptacion(AceptacionRestoAlContado aceptacion)
        {
            if (aceptacion == null)
            {
                return;
            }
            _ = db.Database.ExecuteSqlCommand(SQL_GUARDAR_ACEPTACION,
                new SqlParameter("@Empresa", (aceptacion.Empresa ?? string.Empty).Trim()),
                new SqlParameter("@Pedido", aceptacion.Pedido),
                new SqlParameter("@PlazosPago", (aceptacion.PlazosPago ?? string.Empty).Trim()),
                new SqlParameter("@ImporteMinimo", aceptacion.ImporteMinimo),
                new SqlParameter("@Usuario", (object)aceptacion.Usuario?.Trim() ?? DBNull.Value));
        }

        public SituacionPedidoRestoAlContado LeerSituacion(string empresa, int pedido)
        {
            return db.Database.SqlQuery<SituacionPedidoRestoAlContado>(SQL_SITUACION,
                new SqlParameter("@Empresa", (empresa ?? string.Empty).Trim()),
                new SqlParameter("@Pedido", pedido)).FirstOrDefault();
        }

        public void CambiarPlazosConservandoModo(string empresa, int pedido, string plazos)
        {
            _ = db.Database.ExecuteSqlCommand(SQL_CAMBIAR_PLAZOS,
                new SqlParameter("@Empresa", (empresa ?? string.Empty).Trim()),
                new SqlParameter("@Pedido", pedido),
                new SqlParameter("@PlazosPago", (plazos ?? string.Empty).Trim()));
        }
    }
}
