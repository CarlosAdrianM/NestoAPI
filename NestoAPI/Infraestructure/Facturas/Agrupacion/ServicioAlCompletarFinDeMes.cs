using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Facturas.Agrupacion
{
    /// <summary>
    /// Novedad 1811 (Carlos 30/12/26): «Se queda otro mes» de un pedido «Al completar el pedido» en su segundo cierre sin completarse (ponerlo y
    /// quitarlo), y los pedidos que hay que contar en el aviso de los días 8 al 15. La regla, en <see cref="ReglaAlCompletarConLimite"/>.
    /// </summary>
    public class ServicioAlCompletarFinDeMes
    {
        public const string CODIGO_NO_APLICA = "AL_COMPLETAR_LIMITE_NO_APLICA";
        public const string CODIGO_NO_SIN_COMPLETAR = "AL_COMPLETAR_NO_ESTA_SIN_COMPLETAR";
        public const string CODIGO_PRIMER_CIERRE = "AL_COMPLETAR_NO_HACE_FALTA";
        public const string CODIGO_OBLIGATORIO = "AL_COMPLETAR_YA_SE_FACTURA";

        private readonly NVEntities db;
        private readonly IRepositorioAlCompletarFinDeMes repositorio;
        private readonly Func<DateTime> hoy;

        public ServicioAlCompletarFinDeMes(NVEntities db, IRepositorioAlCompletarFinDeMes repositorio = null, Func<DateTime> hoy = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.repositorio = repositorio ?? new RepositorioAlCompletarFinDeMesSql();
            this.hoy = hoy ?? (() => DateTime.Today);
        }

        /// <summary>
        /// Valida que se quede otro mes, solo para ese cierre. Repetirlo no cambia quién lo validó. 404 si no existe; 409 si el límite no aplica, no
        /// está sin completar, es su primer cierre o ya es el tercero; 400 con un cierre futuro; 503 sin la tabla.
        /// </summary>
        public async Task<PedidoSinCompletarFinDeMes> SeQuedaOtroMes(string empresa, int pedido, DateTime cierre, string usuario)
        {
            if (cierre > ReglaRetencionFinDeMes.PrimerDiaDelMes(hoy()))
            {
                throw new NestoBusinessException($"No se puede decidir el cierre de {ReglaAlCompletarConLimite.NombreMes(cierre)}: ese mes no ha empezado.");
            }
            ExigirTabla();
            if (InterruptorAlCompletarConLimite.Leer() != ModoAlCompletarConLimite.Encendido || cierre < ReglaAlCompletarConLimite.PRIMER_CIERRE)
            {
                throw Conflicto($"El límite de tiempo de los pedidos «Al completar el pedido» no se aplica en el cierre de {ReglaAlCompletarConLimite.NombreMes(cierre)}: no hay nada que validar.",
                    CODIGO_NO_APLICA, empresa, pedido);
            }
            CabPedidoVta cabecera = db.CabPedidoVtas.Include(p => p.LinPedidoVtas).SingleOrDefault(p => p.Empresa == empresa && p.Número == pedido);
            if (cabecera == null)
            {
                throw new NestoBusinessException($"El pedido {pedido} no existe en la empresa {empresa}.") { StatusCode = HttpStatusCode.NotFound };
            }
            bool esDeFinDeMes = cabecera.Periodo_Facturacion?.Trim() == Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES
                && !cabecera.Agrupada && !ReglaPOAgrupacion.TienePO(cabecera.SuPedido);
            PedidoSinCompletarFinDeMes entrada = esDeFinDeMes ? ServicioFacturarFinDeMes.DescribirSinCompletar(cabecera, hoy(), cierre) : null;
            if (entrada == null)
            {
                throw Conflicto($"El pedido {pedido} no es un pedido «Al completar el pedido» de fin de mes con algo servido sin facturar y algo por servir: no hay nada que validar.",
                    CODIGO_NO_SIN_COMPLETAR, empresa, pedido);
            }
            string tramo = ReglaAlCompletarConLimite.Tramo(entrada.MesesSinCompletar ?? 1);
            if (tramo == ReglaAlCompletarConLimite.TRAMO_SE_FACTURA)
            {
                throw Conflicto($"El pedido {pedido} no puede quedarse otro mes: tiene albaranes sin facturar desde el {entrada.FechaPrimerAlbaran:dd/MM/yyyy} y en el cierre de "
                    + $"{ReglaAlCompletarConLimite.NombreMes(cierre)} se factura lo servido.", CODIGO_OBLIGATORIO, empresa, pedido);
            }
            if (tramo == ReglaAlCompletarConLimite.TRAMO_MES_DEL_PEDIDO)
            {
                throw Conflicto($"No hace falta validar el pedido {pedido}: es su primer cierre sin completarse y no se factura.", CODIGO_PRIMER_CIERRE, empresa, pedido);
            }
            await repositorio.Guardar(empresa, pedido, cierre, usuario).ConfigureAwait(true);
            ValidacionAlCompletar validacion = repositorio.Leer(empresa, cierre).FirstOrDefault(v => v.Pedido == pedido)
                ?? new ValidacionAlCompletar { Pedido = pedido, Usuario = usuario, Fecha = DateTime.Now };
            ReglaAlCompletarConLimite.Aplicar(entrada, validacion, false, cierre);
            return entrada;
        }

        /// <summary>Quita la validación: vuelve a estar pendiente de decidir. 404 si no la tenía; 503 sin la tabla.</summary>
        public async Task Quitar(string empresa, int pedido, DateTime cierre, string usuario)
        {
            ExigirTabla();
            if (!await repositorio.Quitar(empresa, pedido, cierre, usuario).ConfigureAwait(true))
            {
                throw new NestoBusinessException($"El pedido {pedido} no estaba validado para quedarse otro mes en el cierre de {ReglaAlCompletarConLimite.NombreMes(cierre)}.")
                {
                    StatusCode = HttpStatusCode.NotFound
                };
            }
        }

        private void ExigirTabla()
        {
            if (!repositorio.TablaExiste())
            {
                throw RepositorioAlCompletarFinDeMesSql.SinTabla();
            }
        }

        private static NestoBusinessException Conflicto(string mensaje, string codigo, string empresa, int pedido)
            => new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo, Empresa = empresa, Pedido = pedido }) { StatusCode = HttpStatusCode.Conflict };

        /// <summary>
        /// Los pedidos sin completar para el aviso de los días 8 al 15: los que el cierre anterior dejó pendientes y lo que les pasará en el
        /// siguiente. Null si el límite no aplica (apagado, en sombra, sin tabla o antes del primer cierre).
        /// </summary>
        public AvisoAlCompletarFinDeMes ParaAviso(IEnumerable<string> empresas, DateTime mesAnterior)
        {
            DateTime cierre = ReglaRetencionFinDeMes.PrimerDiaDelMes(mesAnterior);
            DateTime siguiente = cierre.AddMonths(1);
            if (siguiente < ReglaAlCompletarConLimite.PRIMER_CIERRE || InterruptorAlCompletarConLimite.Leer() != ModoAlCompletarConLimite.Encendido || !repositorio.TablaExiste())
            {
                return null;
            }
            var aviso = new AvisoAlCompletarFinDeMes { Cierre = cierre };
            foreach (string empresa in empresas)
            {
                Dictionary<int, ValidacionAlCompletar> validaciones = repositorio.Leer(empresa, cierre).GroupBy(v => v.Pedido).ToDictionary(g => g.Key, g => g.First());
                foreach (PedidoSinCompletarFinDeMes pedido in LeerSinCompletar(db, empresa, cierre))
                {
                    _ = validaciones.TryGetValue(pedido.Pedido, out ValidacionAlCompletar validacion);
                    ReglaAlCompletarConLimite.Aplicar(pedido, validacion, false, cierre);
                    if (cierre >= ReglaAlCompletarConLimite.PRIMER_CIERRE && pedido.PendienteDeDecidir)
                    {
                        aviso.PendientesDeDecidir.Add(pedido);
                    }
                    else if (ReglaAlCompletarConLimite.Tramo(pedido.MesesSinCompletar.Value + 1) == ReglaAlCompletarConLimite.TRAMO_SE_FACTURA)
                    {
                        aviso.SeFacturanElSiguiente.Add(pedido);
                    }
                    else
                    {
                        aviso.HabraQueDecidir.Add(pedido);
                    }
                }
            }
            return aviso;
        }

        /// <summary>Los «Al completar» de fin de mes (sin P.O. ni agrupar) con albaranes hasta el final de ese mes sin facturar y algo por servir. Con proyección.</summary>
        internal static List<PedidoSinCompletarFinDeMes> LeerSinCompletar(NVEntities db, string empresa, DateTime cierre)
        {
            const string FDM = Constantes.Pedidos.PERIODO_FACTURACION_FIN_DE_MES;
            short albaran = Constantes.EstadosLineaVenta.ALBARAN;
            short pendiente = Constantes.EstadosLineaVenta.PENDIENTE;
            DateTime limite = cierre.AddMonths(1);
            return db.CabPedidoVtas
                .Where(c => c.Empresa == empresa && !c.Agrupada && c.Periodo_Facturacion == FDM && c.MantenerJunto
                    && c.LinPedidoVtas.Any(l => l.Estado == albaran && l.Fecha_Albarán < limite)
                    && c.LinPedidoVtas.Any(l => l.Estado >= pendiente && l.Estado < albaran))
                .Select(c => new
                {
                    c.Número,
                    c.Nº_Cliente,
                    c.Contacto,
                    c.SuPedido,
                    Servidas = c.LinPedidoVtas.Where(l => l.Estado == albaran && l.Fecha_Albarán < limite).Select(l => new { l.Fecha_Albarán, l.Base_Imponible, l.Total }),
                    Pendientes = c.LinPedidoVtas.Count(l => l.Estado >= pendiente && l.Estado < albaran)
                })
                .ToList()
                .Where(c => !ReglaPOAgrupacion.TienePO(c.SuPedido))
                .Select(c => new PedidoSinCompletarFinDeMes
                {
                    Empresa = empresa,
                    Pedido = c.Número,
                    Cliente = c.Nº_Cliente?.Trim(),
                    Contacto = c.Contacto?.Trim(),
                    LineasPendientes = c.Pendientes,
                    FechaPrimerAlbaran = c.Servidas.Min(l => l.Fecha_Albarán)?.Date,
                    MesesSinCompletar = ReglaAlCompletarConLimite.Meses(c.Servidas.Select(l => l.Fecha_Albarán.Value), cierre),
                    BaseImponibleServida = c.Servidas.Sum(l => l.Base_Imponible),
                    TotalServido = c.Servidas.Sum(l => l.Total)
                })
                .OrderBy(p => p.FechaPrimerAlbaran).ThenBy(p => p.Pedido)
                .ToList();
        }
    }

    /// <summary>Novedad 1811: lo que el aviso de los días 8 al 15 dice de los pedidos «Al completar» sin completar.</summary>
    public class AvisoAlCompletarFinDeMes
    {
        /// <summary>El último cierre (el mes anterior al del aviso).</summary>
        public DateTime Cierre { get; set; }
        /// <summary>El último cierre los dejó sin decidir; en el siguiente se facturarán.</summary>
        public IList<PedidoSinCompletarFinDeMes> PendientesDeDecidir { get; } = new List<PedidoSinCompletarFinDeMes>();
        /// <summary>En el siguiente cierre se factura lo servido sí o sí (sin contar los pendientes de decidir).</summary>
        public IList<PedidoSinCompletarFinDeMes> SeFacturanElSiguiente { get; } = new List<PedidoSinCompletarFinDeMes>();
        /// <summary>En el siguiente cierre habrá que decidir.</summary>
        public IList<PedidoSinCompletarFinDeMes> HabraQueDecidir { get; } = new List<PedidoSinCompletarFinDeMes>();

        public int Total => PendientesDeDecidir.Count + SeFacturanElSiguiente.Count + HabraQueDecidir.Count;

        public string Resumen(string separador = "; ")
        {
            string siguiente = ReglaAlCompletarConLimite.NombreMes(Cierre.AddMonths(1));
            var partes = new List<string>();
            if (PendientesDeDecidir.Any())
            {
                partes.Add($"{PendientesDeDecidir.Count} sin decidir en el cierre de {ReglaAlCompletarConLimite.NombreMes(Cierre)}");
            }
            if (SeFacturanElSiguiente.Any())
            {
                partes.Add($"{SeFacturanElSiguiente.Count} de los que se facturará lo servido en {siguiente}");
            }
            if (HabraQueDecidir.Any())
            {
                partes.Add($"{HabraQueDecidir.Count} que habrá que decidir en {siguiente}");
            }
            return string.Join(separador, partes);
        }
    }
}
