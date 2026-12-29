using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Infraestructure.ValidadoresServirJunto;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.NotasEntrega
{
    /// <summary>NestoAPI#542: interruptor de la nota de entrega automática (parámetro NotaEntregaAutomatica).</summary>
    public enum ModoNotaEntregaAutomatica
    {
        Apagado,
        /// <summary>Solo deja en ELMAH la nota que habría creado, para compararla con la que hace almacén a mano.</summary>
        Sombra,
        Encendido
    }

    /// <summary>
    /// NestoAPI#542: cuando un albarán lleva líneas con <c>Recoger</c> (el pedido se factura entero pero esas
    /// unidades no se entregan), prdCrearAlbaránVta ya ha hecho lo suyo (factura la cantidad completa, mueve
    /// solo el stock entregado y marca YaFacturado). Lo que faltaba, y hasta ahora hacía almacén a mano línea
    /// a línea desde el Nesto viejo (138 notas en 2026), es el pedido NOTA DE ENTREGA con lo pendiente: aquí se
    /// crea solo, con la cabecera del pedido original, el modo de servicio heredado y las líneas con
    /// Cantidad = Recoger y YaFacturado, que es lo que ServicioNotasEntrega procesa dando de baja el stock.
    ///
    /// <para>Se crea al hacer el ALBARÁN, no la factura (Carlos, 25/09/26): es cuando el SP marca YaFacturado
    /// y con periodo fin de mes la factura llega semanas después. Nunca rompe el albarán (ya está hecho): un
    /// fallo se registra en ELMAH y se sigue. Nunca se crea dos veces: (PedidoOrigen, AlbaranOrigen) la
    /// identifica. Y nunca es retroactiva: solo actúa sobre albaranes creados con el interruptor encendido.</para>
    /// </summary>
    public class CreadorNotaEntregaPendiente
    {
        internal const string VALOR_SOMBRA = "Sombra";
        internal const string VALOR_ENCENDIDO = "1";
        internal const string MARCA = "NestoAPI#542";

        /// <summary>Cómo empieza la etiqueta del comentario de la nota (el pedido perfecto de #914 la usa como respaldo de NotaEntrega).</summary>
        internal const string PREFIJO_COMENTARIO = "NOTA DE ENTREGA: pendiente de entregar del pedido ";

        /// <summary>
        /// NestoAPI#582: lo que se deja en carpeta casi nunca se entrega el mismo día (y a veces ni se sabe cuándo).
        /// La nota nace con esta fecha para que no entre en el picking hasta que alguien ponga la de verdad (Nesto la
        /// pregunta al hacer el albarán desde el detalle; si no, se cambia a mano).
        /// </summary>
        public static readonly DateTime FECHA_ENTREGA_SIN_DETERMINAR = new DateTime(2099, 12, 31);

        /// <summary>NestoAPI#688: lo que dice la nota que nace con fecha (la casilla estaba marcada en el pedido).</summary>
        internal const string AVISO_SERVIR_AL_HABER_STOCK = "SE SIRVE EN CUANTO HAYA STOCK DE TODO (todo junto).";

        internal const string AVISO_SIN_FECHA = "SIN FECHA DE ENTREGA: ponla cuando se sepa cuándo se entrega (hasta entonces no sale en el picking).";

        private readonly NVEntities db;
        private readonly GestorPedidosVenta gestorPedidos;
        private readonly Action<Exception, string> registrar;
        private readonly Func<string, int, string, string, Task<ClienteFinalLeasing>> buscarLeasing;

        /// <summary>NestoAPI#688: la casilla «¿Servir lo pendiente en cuanto haya stock?» (columna fuera del EDMX). Sustituible en tests.</summary>
        internal IRepositorioServirPendienteAlHaberStock RepositorioServirPendiente { get; set; } = new RepositorioServirPendienteAlHaberStock();

        /// <summary>
        /// NestoAPI#688: la fecha de entrega mínima (hora de corte, ruta y festivos) para una línea que puede salir ya:
        /// (fecha pedida, ruta, almacén). Por defecto, la de GestorPedidosVenta.FechaEntregaAjustada.
        /// </summary>
        internal Func<DateTime, string, string, DateTime> FechaEntregaAjustada { get; set; }

        /// <summary>
        /// Novedad 1564: la entrega elegida con «Pagar todo y servir lo que falta» (empresa, pedido) → la última del rastro de Modificaciones,
        /// o null. Solo se pregunta si lo pendiente es de una tienda. Por defecto, <see cref="LectorEntregaRecogerTienda.Leer"/>.
        /// </summary>
        internal Func<string, int, Task<EntregaGuardadaRecogerTienda>> LeerEntregaRecogerTienda { get; set; }

        /// <summary>
        /// Novedad 1564: (origen, destino) → día de llegada de la próxima reposición, o null. Por defecto, <see cref="LectorProximaReposicionTienda.Leer"/>.
        /// </summary>
        internal Func<string, string, Task<DateTime?>> ProximaLlegadaReposicion { get; set; } = LectorProximaReposicionTienda.Leer;

        public CreadorNotaEntregaPendiente(NVEntities db, GestorPedidosVenta gestorPedidos)
            : this(db, gestorPedidos, null, (empresa, pedido, banco, contactoBanco) => BuscarEnTablaLeasing(db, empresa, pedido, banco, contactoBanco))
        {
        }

        /// <summary>
        /// El registro (ELMAH) y la consulta de la tabla Leasing son sustituibles en tests. Sin consulta, ningún
        /// pedido es de leasing.
        /// </summary>
        internal CreadorNotaEntregaPendiente(NVEntities db, GestorPedidosVenta gestorPedidos, Action<Exception, string> registrar,
            Func<string, int, string, string, Task<ClienteFinalLeasing>> buscarLeasing = null)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
            this.gestorPedidos = gestorPedidos ?? throw new ArgumentNullException(nameof(gestorPedidos));
            this.registrar = registrar ?? ElmahHelper.Log;
            this.buscarLeasing = buscarLeasing ?? ((empresa, pedido, banco, contactoBanco) => Task.FromResult<ClienteFinalLeasing>(null));
        }

        /// <summary>
        /// NestoAPI#582: el cliente final de un pedido facturado a una financiera (renting/leasing), con la
        /// MISMA condición que usa prdCrearAlbaránVta desde 2005 para apuntarle lo recogido: fila viva
        /// (Estado = 0) de ese pedido con el banco y contacto del pedido. La tabla no está en el EDMX.
        /// </summary>
        internal static async Task<ClienteFinalLeasing> BuscarEnTablaLeasing(NVEntities db, string empresa, int pedido, string banco, string contactoBanco)
        {
            const string sql = @"SELECT TOP 1 RTRIM(l.[NºCliente]) AS Cliente, RTRIM(l.Contacto) AS Contacto, RTRIM(c.Ruta) AS Ruta
FROM Leasing l
LEFT JOIN Clientes c ON c.Empresa = l.Empresa AND c.[Nº Cliente] = l.[NºCliente] AND c.Contacto = l.Contacto
WHERE l.Empresa = @p0 AND l.Pedido = @p1 AND l.Estado = 0 AND l.Banco = @p2 AND l.ContactoBanco = @p3";
            return await db.Database.SqlQuery<ClienteFinalLeasing>(sql, empresa, pedido, banco, contactoBanco)
                .FirstOrDefaultAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// El gancho que llama ServicioAlbaranesVenta tras cada albarán. Con su propio contexto (el del
        /// que albaranea puede ir a medias de otra cosa) y sin lanzar nunca.
        /// </summary>
        public static async Task TrasAlbaran(string empresa, int pedido, int albaran, string usuario)
        {
            try
            {
                ModoNotaEntregaAutomatica modo = LeerModo(new LectorParametrosUsuario());
                if (modo == ModoNotaEntregaAutomatica.Apagado)
                {
                    return;
                }
                using (NVEntities db = new NVEntities())
                {
                    db.Configuration.LazyLoadingEnabled = false;
                    db.Configuration.ProxyCreationEnabled = false;
                    var creador = new CreadorNotaEntregaPendiente(db, new GestorPedidosVenta(new ServicioPedidosVenta()));
                    _ = await creador.Crear(empresa, pedido, albaran, usuario, modo).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception(
                    $"[Nota de entrega automática #542] No se ha podido crear la nota con lo pendiente del pedido {pedido} " +
                    $"(albarán {albaran}): {ex.Message}. El albarán está bien; la nota hay que hacerla a mano.", ex), usuario);
            }
        }

        /// <summary>Cualquier fallo al leer el parámetro cuenta como apagado.</summary>
        internal static ModoNotaEntregaAutomatica LeerModo(ILectorParametrosUsuario lector)
        {
            try
            {
                return InterpretarModo(lector.LeerParametro(Constantes.Empresas.EMPRESA_POR_DEFECTO,
                    Constantes.ParametrosUsuario.USUARIO_POR_DEFECTO, Constantes.ParametrosUsuario.NOTA_ENTREGA_AUTOMATICA));
            }
            catch
            {
                return ModoNotaEntregaAutomatica.Apagado;
            }
        }

        internal static ModoNotaEntregaAutomatica InterpretarModo(string valor)
        {
            string v = valor?.Trim();
            if (string.Equals(v, VALOR_SOMBRA, StringComparison.OrdinalIgnoreCase))
            {
                return ModoNotaEntregaAutomatica.Sombra;
            }
            return v == VALOR_ENCENDIDO ? ModoNotaEntregaAutomatica.Encendido : ModoNotaEntregaAutomatica.Apagado;
        }

        /// <summary>
        /// Crea la nota con lo pendiente del albarán, o devuelve null si no hay nada pendiente, ya existe, o el
        /// modo es sombra (entonces deja en ELMAH lo que habría creado).
        /// </summary>
        public async Task<CabPedidoVta> Crear(string empresa, int pedido, int albaran, string usuario, ModoNotaEntregaAutomatica modo)
        {
            if (modo == ModoNotaEntregaAutomatica.Apagado)
            {
                return null;
            }
            CabPedidoVta original = db.CabPedidoVtas.FirstOrDefault(c => c.Empresa == empresa && c.Número == pedido);
            if (original == null || original.NotaEntrega)
            {
                return null;
            }
            List<LinPedidoVta> pendientes = LineasPendientes(db.LinPedidoVtas.Where(l => l.Empresa == empresa && l.Número == pedido), albaran);
            if (!pendientes.Any())
            {
                return null;
            }
            if (db.CabPedidoVtas.Any(c => c.Empresa == empresa && c.PedidoOrigen == pedido && c.AlbaranOrigen == albaran))
            {
                return null;
            }
            // Novedad 1564: si lo pendiente es de una tienda y se eligió cómo servirlo («Pagar todo y servir lo que falta»), manda esa entrega.
            // Sin elección (Recoger escrito en Nesto viejo, notas del picking de Algete), como siempre.
            EntregaGuardadaRecogerTienda entregaTienda = await EntregaElegidaEnTienda(empresa, pedido, pendientes).ConfigureAwait(false);
            if (modo == ModoNotaEntregaAutomatica.Sombra)
            {
                registrar(new Exception(Resumen("SOMBRA: habría creado", pedido, albaran, pendientes) +
                    (entregaTienda == null ? string.Empty : $" Entrega elegida: {entregaTienda.Entrega}.")), usuario);
                return null;
            }

            // NestoAPI#688: con la casilla marcada en el pedido (y «Todo ahora»), la nota nace con fecha, todo junto, y sale
            // en cuanto haya stock de todo lo pendiente, con las reglas de siempre del picking.
            bool servirAlHaberStock = entregaTienda != null
                ? entregaTienda.Entrega == EntregasLoQueFalta.RUTA
                : OpcionesModosPedido.Efectivo(RepositorioServirPendiente.Leer(empresa, pedido),
                    Constantes.Pedidos.ModosFacturacion.Efectivo(original.ModoFacturacion, original.MantenerJunto), esNotaEntrega: false);
            Func<DateTime, string, string, DateTime> ajustar = FechaEntregaAjustada ?? ((fecha, ruta, almacen) => gestorPedidos.FechaEntregaAjustada(fecha, ruta, almacen));

            int numero = db.TomarSiguienteNumeroPedido();
            CabPedidoVta nota = ConstruirCabecera(original, numero, albaran, usuario, DateTime.Today, servirAlHaberStock);
            DateTime? llegadaTienda = null;
            if (entregaTienda?.Entrega == EntregasLoQueFalta.RUTA)
            {
                if (!string.IsNullOrWhiteSpace(entregaTienda.RutaNota))
                {
                    nota.Ruta = entregaTienda.RutaNota.Trim();
                }
                // Novedad 1711: lo que la clienta no se llevó habiendo stock también va en la nota, y se dice (sin eso, el aviso de siempre)
                nota.Comentarios = nota.Comentarios + "\r\n" + (ReglaNoSeLlevaHoy.AvisoNotaRuta(pendientes[0].Almacén, entregaTienda)
                    ?? AvisoPorRuta(pendientes[0].Almacén));
                // Novedad 1711: la marca de «nota Ruta todo junto» (en el mismo SaveChanges): con ella el PUT y «Servir lo que hay» no la parten
                db.Modificaciones.Add(new Modificacion
                {
                    Tabla = ReglaNotaRutaTodoJunto.TABLA_MARCA,
                    Anterior = ReglaNotaRutaTodoJunto.Clave(empresa, numero),
                    Nuevo = ReglaNotaRutaTodoJunto.MarcaNueva(pedido, albaran, pendientes[0].Almacén),
                    Usuario = usuario,
                    Fecha = DateTime.Now
                });
            }
            else if (entregaTienda?.Entrega == EntregasLoQueFalta.RECOGE_EN_TIENDA)
            {
                llegadaTienda = await LlegadaSinLanzar(pendientes[0].Almacén).ConfigureAwait(false);
                // Novedad 1711: lo que no estaba en Algete al pagarlo no llega en esa reposición: el comentario lo separa (la fecha de las
                // líneas NO cambia, ver docs/claude/pedidos-venta.md). Elección anterior o todo con stock: el aviso de siempre.
                string almacenTienda = pendientes[0].Almacén;
                Func<IList<string>, string> avisoDeLoQueFalta = productos => ReglaLoQueFaltaEnAlgete.AvisoNota(almacenTienda, productos, entregaTienda,
                    llegadaTienda, AVISO_SIN_FECHA) ?? AvisoRecogeEnTienda(almacenTienda, llegadaTienda);
                // Novedad 1711 («No se lo lleva hoy»): lo que se queda en la tienda se dice aparte; la nota y su fecha, como siempre
                string aviso = ReglaNoSeLlevaHoy.AvisoNotaRecogeEnTienda(almacenTienda, pendientes.Select(l => l.Producto), entregaTienda,
                    llegadaTienda, AVISO_SIN_FECHA, avisoDeLoQueFalta) ?? avisoDeLoQueFalta(pendientes.Select(l => l.Producto).ToList());
                nota.Comentarios = ComentarioNota(original.Comentarios, original.Número, albaran, aviso);
            }
            ClienteFinalLeasing leasing = await buscarLeasing(empresa, pedido, original.Nº_Cliente?.Trim(), original.Contacto?.Trim()).ConfigureAwait(false);
            if (leasing != null)
            {
                EntregarAlClienteFinal(nota, original, leasing);
            }
            db.CabPedidoVtas.Add(nota);
            foreach (LinPedidoVta pendiente in pendientes)
            {
                // Novedad 1564: por ruta, lo que falta en la tienda sale de Algete
                string almacenNota = entregaTienda?.Entrega == EntregasLoQueFalta.RUTA ? Constantes.Almacenes.ALGETE : pendiente.Almacén?.Trim();
                DateTime? fechaEntrega = servirAlHaberStock ? ajustar(DateTime.Today, nota.Ruta?.Trim(), almacenNota)
                    : llegadaTienda;
                LinPedidoVta linea = ConstruirLinea(pendiente, nota, usuario, fechaEntrega);
                if (entregaTienda?.Entrega == EntregasLoQueFalta.RUTA)
                {
                    linea.Almacén = almacenNota;
                }
                linea.Nº_Cliente = nota.Nº_Cliente;
                linea.Contacto = nota.Contacto;
                gestorPedidos.CalcularImportesLinea(linea, nota.IVA);
                db.LinPedidoVtas.Add(linea);
            }
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
            if (servirAlHaberStock)
            {
                // Sin la columna no se guarda (la nota ya ha nacido con fecha y todo junto: sale igual).
                _ = RepositorioServirPendiente.Guardar(empresa, numero, true);
            }
            return nota;
        }

        /// <summary>
        /// NestoAPI#582: el pedido se facturó a una financiera (renting/leasing) pero la mercancía es del
        /// cliente final de la tabla Leasing: la nota (que no se factura) va a su nombre, a su dirección (el
        /// contacto) y con la ruta de su ficha, y el comentario dice de dónde viene.
        /// </summary>
        internal static void EntregarAlClienteFinal(CabPedidoVta nota, CabPedidoVta original, ClienteFinalLeasing leasing)
        {
            nota.Nº_Cliente = leasing.Cliente?.Trim();
            nota.Contacto = leasing.Contacto?.Trim();
            if (!string.IsNullOrWhiteSpace(leasing.Ruta))
            {
                nota.Ruta = leasing.Ruta.Trim();
            }
            nota.Comentarios = nota.Comentarios + "\r\n" +
                $"LEASING: facturado a {original.Nº_Cliente?.Trim()}/{original.Contacto?.Trim()} en el pedido {original.Número}; " +
                $"se entrega al cliente final {nota.Nº_Cliente}/{nota.Contacto}";
        }

        /// <summary>Las líneas de producto de ESE albarán que se facturaron con unidades sin entregar.</summary>
        internal static List<LinPedidoVta> LineasPendientes(IEnumerable<LinPedidoVta> lineasDelPedido, int albaran)
        {
            return lineasDelPedido
                .Where(l => l.Nº_Albarán == albaran && l.YaFacturado && l.Recoger != 0
                    && l.TipoLinea == Constantes.TiposLineaVenta.PRODUCTO)
                .OrderBy(l => l.Nº_Orden)
                .ToList();
        }

        /// <summary>
        /// La cabecera es la del pedido original (Carlos, 25/09/26: ruta, forma de pago, plazos y vendedor los
        /// del pedido, no los de la ficha), marcada como nota de entrega y con el modo de servicio heredado.
        /// NestoAPI#688: con <paramref name="servirAlHaberStock"/>, todo junto y sin el aviso de «sin fecha» (nace con fecha).
        /// </summary>
        internal static CabPedidoVta ConstruirCabecera(CabPedidoVta original, int numero, int albaran, string usuario, DateTime hoy,
            bool servirAlHaberStock = false)
        {
            byte modoHeredado = servirAlHaberStock ? Constantes.Pedidos.ModosServicio.TODO_JUNTO : ModoServicioHeredado(original);
            return CabeceraNota(original, numero, albaran, usuario, hoy, modoHeredado,
                ComentarioNota(original.Comentarios, original.Número, albaran, conFecha: servirAlHaberStock));
        }

        /// <summary>
        /// EL núcleo de la cabecera de una nota de entrega que nace de otro pedido (la de lo pendiente de #542 y la reposición de un envío
        /// perdido por la agencia): la del original (ruta, forma de pago, plazos y vendedor), marcada como nota, sin modo de facturación ni
        /// nada que retener, con su modo de servicio, su origen y su comentario.
        /// </summary>
        internal static CabPedidoVta CabeceraNota(CabPedidoVta original, int numero, int? albaranOrigen, string usuario, DateTime hoy,
            byte modoServicio, string comentarios)
        {
            CabPedidoVta nota = original.ClonarParaEmpresa(original.Empresa);
            nota.Número = numero;
            nota.Fecha = hoy;
            nota.Primer_Vencimiento = hoy;
            nota.NotaEntrega = true;
            // Una nota no se factura: sin modo de facturación y sin retener nada
            nota.MantenerJunto = false;
            nota.ModoFacturacion = null;
            nota.ModoServicio = modoServicio;
            nota.ServirJunto = Constantes.Pedidos.ModosServicio.EsTodoJunto(modoServicio);
            nota.PedidoOrigen = original.Número;
            nota.AlbaranOrigen = albaranOrigen;
            nota.Comentarios = comentarios;
            nota.AvisarConImporteAlCogerPicking = false; // no hay nada que cobrar al entregar
            nota.Agrupada = false;
            nota.FijarPrimerVto = false;
            nota.Usuario = usuario;
            return nota;
        }

        /// <summary>
        /// El modo de servicio del original, tal cual, salvo el 4 («ahora lo que hay y el resto de una vez»):
        /// la nota ES ese resto, así que va todo junto.
        /// </summary>
        internal static byte ModoServicioHeredado(CabPedidoVta original)
        {
            byte modo = Constantes.Pedidos.ModosServicio.Efectivo(original.ModoServicio, original.ServirJunto);
            // Sugerencia 1340: tampoco el 6: la nota es parte de lo pendiente del cliente, no espera a nada (va todo junto).
            return modo == Constantes.Pedidos.ModosServicio.AHORA_LO_QUE_HAY_Y_EL_RESTO_DE_UNA_VEZ
                || modo == Constantes.Pedidos.ModosServicio.JUNTO_CON_LO_PENDIENTE
                ? Constantes.Pedidos.ModosServicio.TODO_JUNTO
                : modo;
        }

        internal static string ComentarioNota(string comentarioOriginal, int pedido, int albaran, bool conFecha = false)
            => ComentarioNota(comentarioOriginal, pedido, albaran, conFecha ? AVISO_SERVIR_AL_HABER_STOCK : AVISO_SIN_FECHA);

        internal static string ComentarioNota(string comentarioOriginal, int pedido, int albaran, string aviso)
        {
            string etiqueta = $"{PREFIJO_COMENTARIO}{pedido} (albarán {albaran})\r\n" + aviso;
            string original = comentarioOriginal?.Trim();
            return string.IsNullOrEmpty(original) ? etiqueta : original + "\r\n" + etiqueta;
        }

        /// <summary>Novedad 1564: «SE ENVÍA POR RUTA DESDE ALGETE: es lo que faltaba en la tienda de Alcobendas.»</summary>
        internal static string AvisoPorRuta(string almacenTienda, string almacenSalida = Constantes.Almacenes.ALGETE)
            => $"SE ENVÍA POR RUTA DESDE {TextosServirJuntoTienda.Sede(almacenSalida).ToUpperInvariant()}" +
               (string.IsNullOrWhiteSpace(almacenTienda) ? "." : $": es lo que faltaba en la tienda de {TextosServirJuntoTienda.Sede(almacenTienda.Trim())}.");

        /// <summary>
        /// Novedad 1564: «SE RECOGE EN LA TIENDA: llega en la reposición de Algete del 14/12/2026 (prevista).» Sin fecha, además, el aviso de
        /// siempre de «sin fecha».
        /// </summary>
        internal static string AvisoRecogeEnTienda(string almacenTienda, DateTime? llegada)
        {
            string tienda = TextosServirJuntoTienda.Sede(almacenTienda?.Trim());
            return llegada.HasValue
                ? $"SE RECOGE EN LA TIENDA DE {tienda.ToUpperInvariant()}: llega en la reposición de Algete del {llegada.Value.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)} (prevista)."
                : $"SE RECOGE EN LA TIENDA DE {tienda.ToUpperInvariant()}: llega en una reposición de Algete.\r\n{AVISO_SIN_FECHA}";
        }

        /// <summary>
        /// Novedad 1564: la entrega elegida en la tienda, solo si TODO lo pendiente es de un mismo almacén de tienda (Alcobendas o Reina). Las
        /// notas de Algete ni preguntan. Nunca lanza.
        /// </summary>
        private async Task<EntregaGuardadaRecogerTienda> EntregaElegidaEnTienda(string empresa, int pedido, List<LinPedidoVta> pendientes)
        {
            List<string> almacenes = pendientes.Select(l => l.Almacén?.Trim().ToUpperInvariant()).Distinct().ToList();
            if (almacenes.Count != 1 || !TextosServirJuntoTienda.EsTienda(almacenes[0]))
            {
                return null;
            }
            try
            {
                Func<string, int, Task<EntregaGuardadaRecogerTienda>> leer = LeerEntregaRecogerTienda
                    ?? ((e, p) => LectorEntregaRecogerTienda.Leer(db, e, p));
                return await leer(empresa, pedido).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(ex, null);
                return null;
            }
        }

        /// <summary>Novedad 1564: la próxima reposición de Algete a la tienda; null (y la nota nace sin fecha) si no se sabe o falla.</summary>
        private async Task<DateTime?> LlegadaSinLanzar(string almacenTienda)
        {
            try
            {
                return ProximaLlegadaReposicion == null ? null
                    : await ProximaLlegadaReposicion(Constantes.Almacenes.ALGETE, almacenTienda?.Trim()).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(ex, null);
                return null;
            }
        }

        /// <summary>
        /// La línea es la original con las unidades que se quedaron sin entregar, ya facturada (YaFacturado),
        /// limpia de albarán, factura y picking, y con sus importes recalculados para esa cantidad. Conserva la
        /// fecha de modificación del original: el cliente ya ha pagado esas unidades, y esa fecha es la
        /// antigüedad con la que el picking reparte el stock.
        /// </summary>
        internal static LinPedidoVta ConstruirLinea(LinPedidoVta original, CabPedidoVta nota, string usuario, DateTime? fechaEntrega = null)
            => LineaNota(original, nota, (short)original.Recoger, usuario, fechaEntrega);

        /// <summary>
        /// EL núcleo de la línea de una nota de entrega que nace de otra línea: la original con <paramref name="cantidad"/> unidades, ya
        /// facturada (YaFacturado: la nota da de baja el stock al procesarse), limpia de albarán, factura y picking. Sin fecha, la de «sin
        /// determinar» (no entra en el picking hasta que alguien la ponga).
        /// </summary>
        internal static LinPedidoVta LineaNota(LinPedidoVta original, CabPedidoVta nota, short cantidad, string usuario, DateTime? fechaEntrega)
        {
            LinPedidoVta linea = original.ClonarParaEmpresa(nota.Empresa, nota.Número);
            linea.Nº_Orden = 0; // identidad: lo pone la BD
            linea.Cantidad = cantidad;
            linea.Recoger = 0;
            linea.YaFacturado = true;
            linea.Estado = Constantes.EstadosLineaVenta.EN_CURSO;
            linea.Picking = 0;
            linea.Nº_Albarán = null;
            linea.Fecha_Albarán = null;
            linea.Nº_Factura = null;
            linea.Fecha_Factura = null;
            linea.Fecha_Entrega = fechaEntrega ?? FECHA_ENTREGA_SIN_DETERMINAR; // #688: con la casilla, con fecha
            linea.LineaParcial = false;
            linea.VtoBueno = true;
            linea.Usuario = usuario;
            linea.BlancoParaBorrar = MARCA;
            return linea;
        }

        private static string Resumen(string que, int pedido, int albaran, List<LinPedidoVta> pendientes)
        {
            string lineas = string.Join(", ", pendientes.Select(l => $"{l.Producto?.Trim()} × {l.Recoger}"));
            return $"[Nota de entrega automática #542] {que} la nota con lo pendiente del pedido {pedido} (albarán {albaran}): {lineas}.";
        }
    }

    /// <summary>NestoAPI#582: a quién se entrega de verdad un pedido de renting/leasing (tabla Leasing).</summary>
    public class ClienteFinalLeasing
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary>La ruta de su ficha (null si la ficha no existe).</summary>
        public string Ruta { get; set; }
    }
}
