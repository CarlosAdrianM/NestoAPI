using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>Una nota de entrega de un pedido que todavía no tiene fecha de entrega (NestoAPI#582).</summary>
    public class NotaEntregaSinFechaDTO
    {
        public int Numero { get; set; }
        public int Albaran { get; set; }
    }

    /// <summary>
    /// NestoAPI#582: la nota de entrega automática nace sin fecha (<see cref="CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR"/>)
    /// para no colarse en el picking del día. Nesto, al hacer el albarán desde el detalle, pregunta cuándo se entrega:
    /// aquí se buscan las notas sin fecha de ese pedido y se les pone la que diga el usuario.
    /// </summary>
    public class GestorFechaEntregaNotas
    {
        private readonly NVEntities db;

        public GestorFechaEntregaNotas(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        internal Func<DateTime> Hoy { get; set; } = () => DateTime.Today;

        /// <summary>Las notas que nacieron de ese pedido y alguna de cuyas líneas sigue sin fecha.</summary>
        public async Task<List<NotaEntregaSinFechaDTO>> NotasSinFecha(string empresa, int pedido)
        {
            DateTime sinFecha = CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR;
            List<CabPedidoVta> notas = await db.CabPedidoVtas
                .Where(c => c.Empresa == empresa && c.PedidoOrigen == pedido && c.NotaEntrega)
                .ToListAsync().ConfigureAwait(false);
            List<int> numeros = notas.Select(n => n.Número).ToList();
            List<int> conLineasSinFecha = await db.LinPedidoVtas
                .Where(l => l.Empresa == empresa && numeros.Contains(l.Número) && l.Fecha_Entrega == sinFecha)
                .Select(l => l.Número)
                .Distinct()
                .ToListAsync().ConfigureAwait(false);
            return notas
                .Where(n => conLineasSinFecha.Contains(n.Número))
                .OrderBy(n => n.Número)
                .Select(n => new NotaEntregaSinFechaDTO { Numero = n.Número, Albaran = n.AlbaranOrigen ?? 0 })
                .ToList();
        }

        /// <summary>Pone la fecha a las líneas pendientes de la nota y quita el aviso. Devuelve el motivo si no se puede.</summary>
        public async Task<string> PonerFecha(string empresa, int nota, DateTime fechaEntrega, string usuario)
        {
            CabPedidoVta cabecera = await db.CabPedidoVtas
                .SingleOrDefaultAsync(c => c.Empresa == empresa && c.Número == nota).ConfigureAwait(false);
            if (cabecera == null || !cabecera.NotaEntrega)
            {
                return $"El pedido {nota} no es una nota de entrega.";
            }
            if (fechaEntrega.Date < Hoy())
            {
                return $"La fecha de entrega {fechaEntrega:dd/MM/yyyy} ya ha pasado.";
            }
            List<LinPedidoVta> lineas = await db.LinPedidoVtas
                .Where(l => l.Empresa == empresa && l.Número == nota && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO)
                .ToListAsync().ConfigureAwait(false);
            if (lineas.Any(l => (l.Picking ?? 0) != 0))
            {
                return $"La nota {nota} ya tiene picking: la fecha de entrega se cambia desde el pedido.";
            }

            AplicarFecha(cabecera, lineas, fechaEntrega, usuario);
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
            return null;
        }

        /// <summary>
        /// El núcleo de poner la fecha a una nota, sin guardar: la fecha a esas líneas y fuera el aviso de «sin fecha». Lo usan
        /// <see cref="PonerFecha"/> y «Entregar ahora» (sugerencia 1608), que lo guarda junto con el proceso de la nota.
        /// </summary>
        internal static void AplicarFecha(CabPedidoVta cabecera, IEnumerable<LinPedidoVta> lineas, DateTime fechaEntrega, string usuario)
        {
            foreach (LinPedidoVta linea in lineas ?? Enumerable.Empty<LinPedidoVta>())
            {
                linea.Fecha_Entrega = fechaEntrega.Date;
                linea.Usuario = usuario;
            }
            cabecera.Comentarios = QuitarAviso(cabecera.Comentarios);
        }

        /// <summary>NestoAPI#688: la casilla de la nota (columna fuera del EDMX). Sustituible en tests.</summary>
        internal IRepositorioServirPendienteAlHaberStock RepositorioServirPendiente { get; set; } = new RepositorioServirPendienteAlHaberStock();

        /// <summary>NestoAPI#688: la fecha de entrega mínima (fecha, ruta, almacén). Por defecto, la de GestorPedidosVenta.</summary>
        internal Func<DateTime, string, string, DateTime> FechaEntregaAjustada { get; set; } =
            (fecha, ruta, almacen) => new GestorPedidosVenta(new ServicioPedidosVenta()).FechaEntregaAjustada(fecha, ruta, almacen);

        internal const string MOTIVO_SIN_COLUMNA = "Todavía no se puede cambiar: falta preparar la base de datos (NestoAPI#688).";

        /// <summary>
        /// NestoAPI#688 (decisión 9): cambia en la nota «¿Servir lo pendiente en cuanto haya stock?» mientras no tenga picking.
        /// Marcar = la nota sale todo junto en cuanto haya stock: sus líneas pendientes pasan a la fecha mínima de hoy (hora de
        /// corte, ruta y festivos) y el picking decide con sus reglas de siempre. Desmarcar = vuelve a «sin fecha» (31/12/2099)
        /// hasta que alguien la ponga (y entonces avisa el job cuando todo tenga stock). Devuelve el motivo si no se puede.
        /// </summary>
        public async Task<string> CambiarServirAlHaberStock(string empresa, int nota, bool marcar, string usuario)
        {
            CabPedidoVta cabecera = await db.CabPedidoVtas
                .SingleOrDefaultAsync(c => c.Empresa == empresa && c.Número == nota).ConfigureAwait(false);
            if (cabecera == null || !cabecera.NotaEntrega)
            {
                return $"El pedido {nota} no es una nota de entrega.";
            }
            if (!RepositorioServirPendiente.ColumnasExisten())
            {
                return MOTIVO_SIN_COLUMNA;
            }
            List<LinPedidoVta> lineas = await db.LinPedidoVtas
                .Where(l => l.Empresa == empresa && l.Número == nota && l.Estado <= Constantes.EstadosLineaVenta.EN_CURSO
                    && l.Estado >= Constantes.EstadosLineaVenta.PENDIENTE)
                .ToListAsync().ConfigureAwait(false);
            if (lineas.Any(l => (l.Picking ?? 0) != 0))
            {
                return $"La nota {nota} ya tiene picking: ya no se puede cambiar cuándo se sirve.";
            }
            if (!lineas.Any())
            {
                return $"La nota {nota} no tiene nada pendiente de servir.";
            }

            foreach (LinPedidoVta linea in lineas)
            {
                linea.Fecha_Entrega = marcar
                    ? FechaEntregaAjustada(Hoy(), cabecera.Ruta?.Trim(), linea.Almacén?.Trim())
                    : CreadorNotaEntregaPendiente.FECHA_ENTREGA_SIN_DETERMINAR;
                linea.Usuario = usuario;
            }
            string sinAvisos = QuitarAviso(QuitarTexto(cabecera.Comentarios, CreadorNotaEntregaPendiente.AVISO_SERVIR_AL_HABER_STOCK));
            string aviso = marcar ? CreadorNotaEntregaPendiente.AVISO_SERVIR_AL_HABER_STOCK : CreadorNotaEntregaPendiente.AVISO_SIN_FECHA;
            cabecera.Comentarios = string.IsNullOrEmpty(sinAvisos) ? aviso : sinAvisos + "\r\n" + aviso;
            if (marcar)
            {
                // Decisión 1: sale todo junto, de una vez.
                cabecera.ModoServicio = Constantes.Pedidos.ModosServicio.TODO_JUNTO;
                cabecera.ServirJunto = true;
            }
            cabecera.Usuario = usuario;
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
            _ = RepositorioServirPendiente.Guardar(empresa, nota, marcar);
            return null;
        }

        private static string QuitarTexto(string comentarios, string texto)
        {
            if (string.IsNullOrEmpty(comentarios))
            {
                return comentarios;
            }
            return comentarios.Replace("\r\n" + texto, string.Empty).Replace(texto, string.Empty).TrimEnd();
        }

        internal static string QuitarAviso(string comentarios)
        {
            if (string.IsNullOrEmpty(comentarios))
            {
                return comentarios;
            }
            return comentarios
                .Replace("\r\n" + CreadorNotaEntregaPendiente.AVISO_SIN_FECHA, string.Empty)
                .Replace(CreadorNotaEntregaPendiente.AVISO_SIN_FECHA, string.Empty)
                .TrimEnd();
        }
    }
}
