using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.PedidosVenta.Retencion
{
    /// <summary>Lo que ha hecho una pasada de liberación de las retenidas por el NIF.</summary>
    public class ResultadoLiberacionNif
    {
        public int Revisadas { get; set; }
        public int Liberadas { get; set; }
        public List<int> PedidosLiberados { get; set; } = new List<int>();
    }

    /// <summary>
    /// Retención por NIF incorrecto (Carlos, 16/12/26): EL núcleo. Retiene con la misma retención de #698 (modo 5 y fila en
    /// PedidosRetenidos, <see cref="ServicioRetencionPedidos"/>), con el usuario y el prefijo de <see cref="ReglaRetencionNif"/> para
    /// distinguirla de una a mano, sin fecha de revisión. La decisión es siempre <see cref="ReglaRetencionNif.DebeRetener"/>.
    /// <list type="bullet">
    /// <item><see cref="RetenerTrasGuardar"/>: al crear y al modificar el pedido (nunca lanza: el pedido ya está guardado).</item>
    /// <item><see cref="RetenerSinComprobar"/>: el picking, que ya ha decidido con una sola consulta para todos los candidatos.</item>
    /// <item><see cref="MotivoNoLiberar"/> y <see cref="MotivoNoSale"/>: el 409 de «Liberar» y el freno del albarán, la etiqueta y el
    /// envío (sin escribir nada).</item>
    /// <item><see cref="LiberarLasQueYaPueden"/>: las retenidas POR EL NIF (solo esas) vuelven a su modo cuando el NIF ya no está
    /// incorrecto o se apaga el interruptor. Lo llaman el job de cada 15 minutos y los cambios del NIF y del interruptor.</item>
    /// </list>
    /// </summary>
    public class ServicioRetencionNif
    {
        private readonly IRepositorioPedidosRetenidos repositorio;
        private readonly ILectorEstadoNifClientes lector;
        private readonly Func<bool> interruptor;
        private readonly Action<Exception> registrar;
        private readonly ServicioRetencionPedidos retencion;

        public ServicioRetencionNif(IRepositorioPedidosRetenidos repositorio, ILectorEstadoNifClientes lector, Func<bool> interruptor = null,
            Func<DateTime> reloj = null, Action<Exception> registrar = null, IRepositorioPromesaRiesgo promesas = null,
            Func<RetencionPedidoDTO, CabeceraPedidoRetencion, List<int>, Task> avisarAlmacen = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.lector = lector ?? throw new ArgumentNullException(nameof(lector));
            this.interruptor = interruptor ?? InterruptorRetencionNif.Encendido;
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex, ReglaRetencionNif.USUARIO));
            // La retención de siempre (#698). Si el pedido ya tenía picking (un PUT de un pedido en preparación), avisa a Almacén
            // como cualquier retención: la mercancía que está en marcha no puede salir sin factura.
            retencion = new ServicioRetencionPedidos(repositorio, promesas, reloj, this.registrar, avisarAlmacen);
        }

        /// <summary>El de producción.</summary>
        public static ServicioRetencionNif Crear(Func<RetencionPedidoDTO, CabeceraPedidoRetencion, List<int>, Task> avisarAlmacen = null)
            => new ServicioRetencionNif(new RepositorioPedidosRetenidos(), new LectorEstadoNifClientes(), promesas: new RepositorioPromesaRiesgo(),
                avisarAlmacen: avisarAlmacen);

        /// <summary>
        /// B: ya guardado el pedido (POST o PUT) y validado el NIF. Si toca, lo retiene y devuelve el aviso para la respuesta; si ya estaba
        /// retenido (por el NIF o por otra cosa), no toca nada y devuelve el aviso igual. Null si no hay nada que decir. Nunca lanza.
        /// </summary>
        public async Task<AvisoPedidoDTO> RetenerTrasGuardar(string empresa, int pedido, ResultadoValidacionNif estado, string usuario, bool presupuesto = false)
        {
            try
            {
                if (estado?.Estado != EstadoValidacionNif.Incorrecto || presupuesto || !interruptor())
                {
                    return null;
                }
                if (TransaccionDeFuera())
                {
                    // Dentro del TransactionScope de quien llama (unir pedidos, ampliación, cambio de cliente) otra conexión escalaría a
                    // MSDTC y mataría la transacción entera: se retiene por Hangfire cuando se confirme. Mientras, el albarán y la
                    // etiqueta lo frenan igual. Sin aviso en la respuesta (aún no está retenido).
                    RetenerAlConfirmar(Empresa(empresa), pedido);
                    return null;
                }
                if (!repositorio.TablaExiste())
                {
                    return null;
                }
                CabeceraPedidoRetencion cabecera = await repositorio.LeerCabecera(Empresa(empresa), pedido).ConfigureAwait(false);
                if (cabecera == null || !ReglaRetencionNif.DebeRetener(Datos(cabecera, estado.Estado, presupuesto, true)))
                {
                    return null;
                }
                RetencionPedidoDTO viva = await repositorio.LeerActiva(cabecera.Empresa, pedido).ConfigureAwait(false);
                if (viva == null)
                {
                    ResultadoRetencion hecho = await RetenerSinComprobar(cabecera.Empresa, pedido, cabecera.Cliente, estado).ConfigureAwait(false);
                    if (hecho?.Retencion == null)
                    {
                        return null;
                    }
                }
                return ReglaRetencionNif.AvisoGuardado(cabecera.Empresa, pedido, cabecera.Cliente, estado.Nif);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Retención por NIF] No se ha podido retener el pedido {pedido} tras guardarlo (se queda sin retener; " +
                    $"el albarán y la etiqueta lo frenan igual): {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// B en el PUT (y en el job de después de una transacción): el estado del NIF ya guardado (sin preguntar a la AEAT; el POST ya lo
        /// validó) y <see cref="RetenerTrasGuardar"/>. Nunca lanza.
        /// </summary>
        public async Task<AvisoPedidoDTO> RetenerTrasModificar(string empresa, int pedido, string cliente, string usuario)
        {
            try
            {
                if (!interruptor() || string.IsNullOrWhiteSpace(cliente))
                {
                    return null;
                }
                ResultadoValidacionNif estado = await lector.Leer(cliente).ConfigureAwait(false);
                return await RetenerTrasGuardar(empresa, pedido, estado, usuario).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Retención por NIF] No se ha podido mirar el NIF tras modificar el pedido {pedido}: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>Para los tests: ¿hay un TransactionScope de quien llama? (null = System.Transactions.Transaction.Current).</summary>
        internal Func<bool> HayTransaccionDeFuera { get; set; }
        /// <summary>Para los tests: qué se hace al confirmarse (null = Hangfire tras el commit).</summary>
        internal Action<string, int> RetenerAlConfirmarSustituto { get; set; }

        private bool TransaccionDeFuera() => HayTransaccionDeFuera != null ? HayTransaccionDeFuera() : System.Transactions.Transaction.Current != null;

        private void RetenerAlConfirmar(string empresa, int pedido)
        {
            if (RetenerAlConfirmarSustituto != null)
            {
                RetenerAlConfirmarSustituto(empresa, pedido);
                return;
            }
            System.Transactions.Transaction.Current.TransactionCompleted += (sender, e) =>
            {
                try
                {
                    if (e.Transaction?.TransactionInformation.Status != System.Transactions.TransactionStatus.Committed)
                    {
                        return;
                    }
                    using (new System.Transactions.TransactionScope(System.Transactions.TransactionScopeOption.Suppress))
                    {
                        _ = Hangfire.BackgroundJob.Enqueue(() => RetencionNifJobsService.RetenerPedido(empresa, pedido));
                    }
                }
                catch (Exception ex)
                {
                    registrar(new Exception($"[Retención por NIF] No se ha podido encolar la retención del pedido {pedido} (el picking lo retiene): {ex.Message}", ex));
                }
            };
        }

        /// <summary>
        /// D: el bloqueo de «Liberar» a mano de siempre (<paramref name="otro"/>, p. ej. la consulta de reembolso abierta) y, detrás, el del
        /// NIF. <paramref name="crear"/> para los tests (null = el de producción).
        /// </summary>
        public static Func<string, int, Task<string>> ConBloqueoNif(Func<string, int, Task<string>> otro, Func<ServicioRetencionNif> crear = null)
            => async (empresa, pedido) =>
                (otro == null ? null : await otro(empresa, pedido).ConfigureAwait(false))
                ?? await (crear ?? (() => Crear()))().MotivoNoLiberar(empresa, pedido).ConfigureAwait(false);

        /// <summary>Retiene ya, sin volver a decidir (el llamante ya lo ha hecho con LA regla). Devuelve lo que diga la retención de #698.</summary>
        public Task<ResultadoRetencion> RetenerSinComprobar(string empresa, int pedido, string cliente, ResultadoValidacionNif estado)
            => retencion.Retener(Empresa(empresa), pedido, new RetenerPedidoRequest
            {
                Motivo = ReglaRetencionNif.MotivoRetencion(cliente, estado?.Nif, estado?.ResultadoAeat)
            }, ReglaRetencionNif.USUARIO);

        /// <summary>
        /// D: el motivo del 409 de «Liberar» (cualquier retención: la de a mano tampoco puede acabar con el pedido saliendo con el NIF
        /// mal), o null si se puede liberar. Si no se puede comprobar, se deja liberar (y a ELMAH): el picking y el albarán lo frenan.
        /// </summary>
        public async Task<string> MotivoNoLiberar(string empresa, int pedido)
        {
            try
            {
                (CabeceraPedidoRetencion cabecera, ResultadoValidacionNif estado) = await Decidir(empresa, pedido).ConfigureAwait(false);
                return cabecera == null ? null : ReglaRetencionNif.MensajeNoSeLibera(pedido, cabecera.Cliente, estado.Nif);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Retención por NIF] Pedido {pedido}: no se ha podido comprobar el NIF antes de liberarlo (se libera): {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>
        /// C: el freno del albarán, la etiqueta y el envío para un pedido de un cliente con el NIF incorrecto, aunque no esté retenido
        /// (pedidos de antes, tiendas, caminos que no pasan por el POST). No escribe nada. Null si sale. Nunca lanza.
        /// </summary>
        public async Task<string> MotivoNoSale(string empresa, int pedido)
        {
            try
            {
                (CabeceraPedidoRetencion cabecera, ResultadoValidacionNif estado) = await Decidir(empresa, pedido).ConfigureAwait(false);
                return cabecera == null ? null : ReglaRetencionNif.MensajeNoSale(pedido, cabecera.Cliente, estado.Nif);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Retención por NIF] Pedido {pedido}: no se ha podido comprobar el NIF antes de dejarlo salir (sale): {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>La cabecera y el estado si el pedido se tiene que retener; (null, null) si no. El interruptor, lo primero (sin leer nada más).</summary>
        private async Task<(CabeceraPedidoRetencion, ResultadoValidacionNif)> Decidir(string empresa, int pedido)
        {
            if (!interruptor())
            {
                return (null, null);
            }
            CabeceraPedidoRetencion cabecera = await repositorio.LeerCabecera(Empresa(empresa), pedido).ConfigureAwait(false);
            if (cabecera == null || !ReglaRetencionNif.AplicaAlPedido(cabecera.Empresa, cabecera.Cliente, cabecera.Iva, cabecera.NotaEntrega, false, cabecera.QuedaPendiente, cabecera.ImportePendiente < 0))
            {
                return (null, null);
            }
            ResultadoValidacionNif estado = await lector.Leer(cabecera.Cliente).ConfigureAwait(false);
            return ReglaRetencionNif.DebeRetener(Datos(cabecera, estado?.Estado, false, true)) ? (cabecera, estado) : (null, null);
        }

        /// <summary>
        /// E: las retenidas POR EL NIF de la empresa por defecto (de un cliente o de todos) que ya pueden salir vuelven a su modo. Antes de
        /// soltar una con el NIF sin validar se pregunta a la AEAT (un NIF cambiado por otro igual de malo no la suelta). Un pedido que ya
        /// no tiene nada pendiente también se suelta (la fila se cierra). Cada pedido por su lado: un fallo va a ELMAH y sigue.
        /// </summary>
        public async Task<ResultadoLiberacionNif> LiberarLasQueYaPueden(string cliente = null)
        {
            var resultado = new ResultadoLiberacionNif();
            if (!repositorio.TablaExiste())
            {
                return resultado;
            }
            string soloCliente = cliente?.Trim();
            List<PedidoRetenidoListadoDTO> retenidas = (await repositorio.LeerListado(Constantes.Empresas.EMPRESA_POR_DEFECTO).ConfigureAwait(false)
                ?? new List<PedidoRetenidoListadoDTO>())
                .Where(r => ReglaRetencionNif.EsRetencionPorNif(r) && (string.IsNullOrEmpty(soloCliente) || string.Equals(r.Cliente?.Trim(), soloCliente, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (retenidas.Count == 0)
            {
                return resultado;
            }
            bool encendido = interruptor();
            var estados = new Dictionary<string, ResultadoValidacionNif>(StringComparer.OrdinalIgnoreCase);
            foreach (PedidoRetenidoListadoDTO retenida in retenidas)
            {
                resultado.Revisadas++;
                try
                {
                    string motivo = await MotivoLiberacion(retenida, encendido, estados).ConfigureAwait(false);
                    if (motivo == null)
                    {
                        continue;
                    }
                    ResultadoRetencion liberada = await retencion.Liberar(retenida.Empresa, retenida.Pedido, ReglaRetencionNif.USUARIO, motivo).ConfigureAwait(false);
                    if (liberada.Error == null && !liberada.NoEncontrado)
                    {
                        resultado.Liberadas++;
                        resultado.PedidosLiberados.Add(retenida.Pedido);
                    }
                    else
                    {
                        // El pedido ya no existe o la fila se cerró entre medias: que no vuelva a salir.
                        _ = await repositorio.Liberar(retenida.Id, DateTime.Now, ReglaRetencionNif.USUARIO, liberada.Error ?? "Pedido inexistente").ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    registrar(new Exception($"[Retención por NIF] No se ha podido revisar el pedido retenido {retenida.Pedido}: {ex.Message}", ex));
                }
            }
            return resultado;
        }

        /// <summary>Por qué se suelta (texto de MotivoLiberacion) o null si sigue retenida.</summary>
        private async Task<string> MotivoLiberacion(PedidoRetenidoListadoDTO retenida, bool encendido, Dictionary<string, ResultadoValidacionNif> estados)
        {
            if (!encendido)
            {
                return ReglaRetencionNif.MOTIVO_LIBERACION_APAGADO;
            }
            CabeceraPedidoRetencion cabecera = await repositorio.LeerCabecera(retenida.Empresa, retenida.Pedido).ConfigureAwait(false);
            if (cabecera == null)
            {
                return ReglaRetencionNif.MOTIVO_LIBERACION_NO_APLICA;
            }
            if (!ReglaRetencionNif.AplicaAlPedido(cabecera.Empresa, cabecera.Cliente, cabecera.Iva, cabecera.NotaEntrega, false, cabecera.QuedaPendiente, cabecera.ImportePendiente < 0))
            {
                return ReglaRetencionNif.MOTIVO_LIBERACION_NO_APLICA;
            }
            if (!estados.TryGetValue(cabecera.Cliente ?? string.Empty, out ResultadoValidacionNif estado))
            {
                estado = await lector.Leer(cabecera.Cliente, validarSiHaceFalta: true).ConfigureAwait(false);
                estados[cabecera.Cliente ?? string.Empty] = estado;
            }
            return estado?.Estado == EstadoValidacionNif.Incorrecto ? null : ReglaRetencionNif.MOTIVO_LIBERACION_CORREGIDO;
        }

        private DatosRetencionNif Datos(CabeceraPedidoRetencion cabecera, EstadoValidacionNif? estado, bool presupuesto, bool? encendido = null) => new DatosRetencionNif
        {
            InterruptorEncendido = encendido ?? interruptor(),
            EstadoNif = estado,
            Empresa = cabecera.Empresa,
            Cliente = cabecera.Cliente,
            Iva = cabecera.Iva,
            NotaEntrega = cabecera.NotaEntrega,
            Presupuesto = presupuesto,
            QuedaPendiente = cabecera.QuedaPendiente,
            EsAbono = cabecera.ImportePendiente < 0
        };

        private static string Empresa(string empresa) => string.IsNullOrWhiteSpace(empresa) ? Constantes.Empresas.EMPRESA_POR_DEFECTO : empresa.Trim();
    }
}
