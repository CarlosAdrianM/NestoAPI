using NestoAPI.Models.RecursosHumanos;
using System;
using System.Collections.Generic;
using System.Linq;
using static NestoAPI.Models.Constantes;

namespace NestoAPI.Models.Picking
{
    public class GestorPicking
    {
        private ModulosPicking modulos;
        private List<PedidoPicking> candidatos;
        private List<PedidoPicking> retenidosPorPrepago;
        // NestoAPI#362: pedidos retirados porque la entrega caería en día que el cliente cierra
        private List<PedidoPicking> sinSalirPorCierreCliente;
        private DateTime diaEntregaPicking;
        private bool ignorarCierreCliente;
        // NestoAPI#608: el pedido del picking de UN pedido (null en los de cliente y rutas), para explicar por qué no sale
        private int? pedidoUnico;
        private string empresaPedidoUnico;
        private NVEntities db = new NVEntities();

        /// <summary>
        /// Carlos 26/11/26: quien saca el picking (va en el aviso «pedidoCambiado» con Motivo «PickingSacado»). Lo pone el controlador;
        /// sin él (jobs), <see cref="USUARIO_POR_DEFECTO"/>.
        /// </summary>
        public string Usuario { get; set; }

        public const string USUARIO_POR_DEFECTO = "Almacén";

        // Picking por tandas (30/12/26). Todo lo de aquí abajo solo lo usa Infraestructure.Picking.Tandas; sin ello, el picking de siempre.
        /// <summary>El applock ya lo tiene quien llama (congelar la lista y sacar la tanda van bajo UNO solo): no se vuelve a pedir.</summary>
        internal bool BloqueoYaTomado { get; set; }
        /// <summary>El picking que ya está grabado en la base de datos (0 = todavía ninguno): si algo falla después, el picking existe.</summary>
        internal int NumeroPickingGrabado { get; private set; }
        /// <summary>No ha salido nada por razones de negocio (el error que se lanza lo explica): no es un fallo.</summary>
        internal bool NadaQueSacar { get; private set; }
        /// <summary>Por qué no ha salido cada pedido descartado. Solo en las tandas (<see cref="SacarPicking(List{Infraestructure.Picking.Tandas.ClavePedido}, DateTime)"/>).</summary>
        internal Dictionary<Infraestructure.Picking.Tandas.ClavePedido, string> MotivosDescartados { get; } =
            new Dictionary<Infraestructure.Picking.Tandas.ClavePedido, string>();
        private bool soloDecidir;
        private bool explicarDescartados;

        public GestorPicking(ModulosPicking modulos)
        {
            this.modulos = modulos;
        }
        /// <summary>
        /// Picking interactivo: el horizonte de entrega se DEDUCE de la hora, como siempre.
        /// </summary>
        public void SacarPicking()
        {
            SacarPicking(FechaPickingAhora(Constantes.Empresas.EMPRESA_POR_DEFECTO));
        }

        /// <summary>
        /// NestoAPI#361: picking con el horizonte de entrega COMO DATO, no deducido del reloj.
        ///
        /// El horizonte decide hasta qué fecha de entrega se sirve
        /// (<c>BorrarLineasEntregaFutura</c> quita las líneas con FechaEntrega mayor), y hasta
        /// ahora salía siempre de <c>CalcularFechaPicking(DateTime.Now)</c>. Eso hacía que el
        /// picking de cierre de las 11h fuera peligrosamente sensible al segundo exacto en que
        /// arrancara: a las 10:59:59 servía HOY, y a las 11:00:01 pasaba a servir también lo de
        /// MAÑANA, adelantando un día las entregas sin que nadie se enterase. Se toreaba
        /// programando la tarea a las 10:59:40, a costa de dejar fuera los pedidos metidos en
        /// esos últimos 20 segundos (que el propio PedidosVentaController sí permite meter,
        /// porque su corte son las 11h en punto).
        ///
        /// El picking de cierre no necesita preguntarle la hora a nadie: ya sabe que sirve para
        /// hoy. Pasándolo como dato, da igual que la tarea arranque a las 11:00:00, a las
        /// 11:00:30 o tarde por lo que sea.
        /// </summary>
        /// <param name="fechaPicking">Fecha de entrega hasta la que se sirve en este picking.</param>
        public void SacarPicking(DateTime fechaPicking)
        {
            EnExclusiva(() =>
            {
                candidatos = modulos.rellenadorPicking.Rellenar();
                Ejecutar(fechaPicking);
            });
        }

        /// <summary>Picking «solo online» (30/12/26): del picking de siempre, solo los pedidos de tienda online y Amazon. Horizonte del interactivo.</summary>
        public void SacarPickingOnline(ICollection<string> formasVentaOnline)
        {
            EnExclusiva(() =>
            {
                candidatos = modulos.rellenadorPicking.RellenarOnline(formasVentaOnline);
                Ejecutar(FechaPickingAhora(Constantes.Empresas.EMPRESA_POR_DEFECTO));
            });
        }

        /// <summary>Una tanda (30/12/26): exactamente esos pedidos, con la decisión y el reparto de stock de siempre.</summary>
        internal void SacarPicking(List<Infraestructure.Picking.Tandas.ClavePedido> pedidos, DateTime fechaPicking)
        {
            explicarDescartados = true;
            EnExclusiva(() =>
            {
                candidatos = modulos.rellenadorPicking.Rellenar(pedidos);
                Ejecutar(fechaPicking);
            });
        }

        /// <summary>
        /// Lista del día (30/12/26): decide qué sacaría el picking de cierre, con la MISMA decisión, y no asigna picking ni toca lo que sale. Con
        /// lo que no sale hace lo de siempre (pendientes y correos), porque las tandas ya no lo miran. Los que salen quedan en <see cref="PedidosEnPicking"/>.
        /// </summary>
        internal void DecidirPicking(DateTime fechaPicking)
        {
            soloDecidir = true;
            SacarPicking(fechaPicking);
        }

        public void SacarPicking(List<Ruta> rutas)
        {
            SacarPickingDeRutas(rutas, () => FechaPickingAhora(Constantes.Empresas.EMPRESA_POR_DEFECTO));
        }

        /// <summary>NestoAPI#764: el picking de esas rutas con el horizonte de entrega como dato (el automático de las rutas
        /// internas de las 9:00 declara hoy, como el de cierre de las 11).</summary>
        public void SacarPicking(List<Ruta> rutas, DateTime fechaPicking)
        {
            SacarPickingDeRutas(rutas, () => fechaPicking);
        }

        private void SacarPickingDeRutas(List<Ruta> rutas, Func<DateTime> fechaPicking)
        {
            EnExclusiva(() =>
            {
                candidatos = modulos.rellenadorPicking.Rellenar(rutas);
                Ejecutar(fechaPicking());
            });
        }

        /// <param name="ignorarCierreCliente">El usuario ha confirmado «¿Aún así quieres asignarle picking?» después de
        /// que el pedido no saliera porque el cliente cierra el día de la entrega (01/10/26). Solo en el picking de UN
        /// pedido: en los de cliente y de rutas la regla se aplica siempre.</param>
        public void SacarPicking(string empresa, int numeroPedido, bool ignorarCierreCliente = false)
        {
            this.ignorarCierreCliente = ignorarCierreCliente;
            pedidoUnico = numeroPedido;
            empresaPedidoUnico = empresa;
            EnExclusiva(() =>
            {
                candidatos = modulos.rellenadorPicking.Rellenar(empresa, numeroPedido);
                Ejecutar(FechaPickingAhora(empresa));
            });
        }

        public void SacarPicking(string cliente)
        {
            EnExclusiva(() =>
            {
                candidatos = modulos.rellenadorPicking.Rellenar(cliente);
                Ejecutar(FechaPickingAhora(Constantes.Empresas.EMPRESA_POR_DEFECTO));
            });
        }

        // NestoAPI#405: el picking NO era idempotente frente a dos ejecuciones solapadas.
        //
        // Entre el Rellenar() (que lee las líneas con Picking null) y el SaveChanges del
        // finalizador pasan segundos: reserva de stock, portes, pendientes y ubicaciones. Dos
        // peticiones que entren dentro de esa ventana leen AMBAS las mismas líneas como
        // disponibles y las procesan las dos. El número de picking de la línea se pisa (gana el
        // último UPDATE) y no se nota, pero las ubicaciones NO se pisan: cada pasada reserva la
        // suya, y la línea acaba con el DOBLE de unidades ubicadas. Como el SP del packing suma
        // las ubicaciones de cada línea, la hoja sale con el doble y el almacén serviría de más.
        //
        // Pasó el 25/08/2026 con el picking 99327 (pedidos 924333, 924798 y 924799): la huella
        // fue un número de picking consumido y sin usar, el 99326.
        //
        // Toda la ejecución pasa a ser sección crítica, con el mismo applock de #294. Se libera
        // en el finally, y como los SaveChanges van en autocommit, cuando la segunda entra ya ve
        // las líneas con su picking asignado y el filtro del rellenador las deja fuera.
        private const string RECURSO_BLOQUEO = "Picking:SacarPicking";
        private const int TIMEOUT_BLOQUEO_MS = 120000;  // el picking de cierre es largo

        private void EnExclusiva(Action accion)
        {
            try
            {
                EnExclusivaSinTraducir(accion);
            }
            catch (Exception ex) when (Infraestructure.Picking.ErrorInventarioPendientePicking.EsErrorDeInventario(ex))
            {
                // Incidencias 1227 y 1057 (12/11/26): el disparador del inventario no dice ni qué producto ni de quién. Ya fuera del
                // applock (se ha soltado en el finally) se leen las filas pendientes y se dice; si no se puede, el error de siempre.
                Exception traducida = Infraestructure.Picking.ErrorInventarioPendientePicking.Traducir(ex, LeerInventarioPendiente,
                    ProductosDelPicking());
                if (traducida == null)
                {
                    throw;
                }
                throw traducida;
            }
        }

        /// <summary>Incidencias 1227 y 1057: (almacén, producto) de las líneas de los candidatos que se estaban sacando.</summary>
        private List<KeyValuePair<string, string>> ProductosDelPicking()
        {
            return (candidatos ?? new List<PedidoPicking>())
                .Where(c => c?.Lineas != null)
                .SelectMany(c => c.Lineas)
                .Where(l => l != null && !string.IsNullOrWhiteSpace(l.Producto))
                .Select(l => new KeyValuePair<string, string>(l.Almacen?.Trim(), l.Producto.Trim()))
                .ToList();
        }

        /// <summary>
        /// Incidencias 1227 y 1057: las filas que mira el disparador (Estado 1, sin NºTraspaso, fuera de REI). Solo lectura, con un
        /// contexto aparte: el del picking puede llevar cambios a medias del SaveChanges que ha fallado.
        /// </summary>
        private static List<Infraestructure.Picking.FilaInventarioPendientePicking> LeerInventarioPendiente()
        {
            using (var contexto = new NVEntities())
            {
                string sinControl = Infraestructure.Picking.ErrorInventarioPendientePicking.ALMACEN_SIN_CONTROL;
                return contexto.Inventarios
                    .Where(i => i.Estado == 1 && i.NºTraspaso == null && i.Almacén != sinControl)
                    .Select(i => new Infraestructure.Picking.FilaInventarioPendientePicking
                    {
                        NumeroOrden = i.NºOrden,
                        Empresa = i.Empresa,
                        Almacen = i.Almacén,
                        Fecha = i.Fecha,
                        Producto = i.Número,
                        Descripcion = i.Descripción,
                        Pasillo = i.Pasillo,
                        Fila = i.Fila,
                        Columna = i.Columna,
                        Usuario = i.Usuario
                    })
                    .ToList();
            }
        }

        private void EnExclusivaSinTraducir(Action accion)
        {
            if (BloqueoYaTomado)
            {
                accion();
                return;
            }
            EnExclusiva(db, accion);
        }

        /// <summary>EL applock del picking, sobre la conexión de ese contexto. También lo toma ServicioPickingTandas para toda la tanda.</summary>
        internal static void EnExclusiva(NVEntities db, Action accion)
        {
            System.Data.Common.DbConnection conexion = db.Database.Connection;
            // El applock de ámbito Session vive mientras viva la CONEXIÓN, así que hay que
            // abrirla a mano: si se deja al pool, EF la devuelve entre operaciones y el bloqueo
            // se soltaría a mitad de picking.
            bool laAbrimosAqui = conexion.State != System.Data.ConnectionState.Open;
            if (laAbrimosAqui)
            {
                conexion.Open();
            }
            try
            {
                _ = db.Database.ExecuteSqlCommand(
                    @"DECLARE @resultado int;
                      EXEC @resultado = sp_getapplock @Resource = @p0, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = @p1;
                      IF @resultado < 0 RAISERROR('Ya se está sacando otro picking en este momento. Espere a que termine e inténtelo de nuevo.', 16, 1);",
                    RECURSO_BLOQUEO, TIMEOUT_BLOQUEO_MS);
                try
                {
                    accion();
                }
                finally
                {
                    _ = db.Database.ExecuteSqlCommand(
                        "EXEC sp_releaseapplock @Resource = @p0, @LockOwner = 'Session';", RECURSO_BLOQUEO);
                }
            }
            finally
            {
                if (laAbrimosAqui)
                {
                    conexion.Close();
                }
            }
        }


        public List<PedidoPicking> PedidosEnPicking()
        {
            return candidatos;
        }

        private void Ejecutar(DateTime fechaPicking)
        {
            List<StockProducto> stocks;
            List<LineaPedidoPicking> todasLasLineas;

            stocks = modulos.rellenadorStocks.Rellenar(candidatos);

            todasLasLineas = modulos.rellenadorPicking.RellenarTodasLasLineas(candidatos);

            // NestoAPI#482 (modo 3): el pool ANTES de repartir, porque Reservar consume los stocks.
            List<StockProducto> stocksIniciales = stocks.Select(st => st.Clonar()).ToList();

            GestorReservasStock.Reservar(stocks, candidatos, todasLasLineas);

            GestorReposicionTiendas.MarcarEsperas(stocksIniciales, candidatos, todasLasLineas);

            GestorReservasStock.BorrarLineasQueNoDebenSalir(candidatos, fechaPicking);

            // NestoAPI#764: los pedidos de ruta interna con día de reparto por código postal se preparan el mismo día del reparto
            // y solo el día que les toca (salvo en el picking de un solo pedido: lo decide almacén). NestoAPI#841: un día sin
            // reparto propio no le toca a ninguno (se van al siguiente día de su ruta).
            List<PedidoPicking> noLesTocaHoy = GestorRutaInternaPicking.Aplicar(candidatos, DateTime.Today,
                GestorFestivos.EsFestivoRepartoPropio, mirarDiaDeReparto: !pedidoUnico.HasValue);
            foreach (PedidoPicking pedido in noLesTocaHoy)
            {
                System.Diagnostics.Trace.WriteLine($"[Picking#764] Pedido {pedido.Id} no sale: su día de reparto por nuestra ruta es el {pedido.PrimeraEntregaFuturaQuitada:dd/MM/yyyy}");
            }

            // NestoAPI#362: si la entrega (el laborable siguiente a la salida) cae en un día que
            // el cliente cierra, el pedido no sale en esta pasada; se reevalúa en la siguiente.
            DateTime diaEntrega = GestorDiasEnServir.CalcularDiaEntrega(fechaPicking,
                f => GestorFestivos.EsFestivo(f, Constantes.Almacenes.ALGETE));
            // NestoAPI#588: si la ruta del pedido ya es propia, se entrega el mismo día del picking (sugerencia 1110, Carlos
            // 06/11/26), no el laborable siguiente a la salida de la agencia. NestoAPI#841: si ese día no hay reparto propio, el
            // siguiente en que sí.
            DateTime diaEntregaRutaPropia = GestorDiasEnServir.CalcularDiaEntregaRutaPropia(fechaPicking,
                GestorFestivos.EsFestivoRepartoPropio);
            // NestoAPI#764: los de ruta interna con día de reparto se entregan hoy, el día en que se preparan
            sinSalirPorCierreCliente = GestorDiasEnServir.RetirarPedidosDeClientesCerrados(candidatos, diaEntrega, diaEntregaRutaPropia,
                DateTime.Today, ignorarCierreCliente);
            diaEntregaPicking = diaEntrega;

            // 27/10/26 (Carlos, caso David): una muestra (MMP) sin stock no retiene el pedido ni se queda pendiente. Si sin
            // ella el pedido sale, se quita del pedido (en memoria aquí; en BD, EscribirMuestrasQuitadas, solo si al final
            // sale). Antes de «todo ahora», para que la muestra sin stock no acabe en Recoger, y antes de decidir qué sale.
            // Novedades 1302 (17/11/26): el saldo a favor de un cliente se reparte una sola vez entre sus pedidos PRE (el más
            // antiguo primero). Antes de los ensayos, para que ya vean lo que se llevan los demás.
            _ = RepartoSaldoAFavorPrepago.Preparar(candidatos);

            // Sugerencia 1340: los pedidos en modo 6 esperan a lo pendiente del cliente que ni siquiera está en esta pasada.
            JuntoConPendientePicking.MarcarEsperasIniciales(candidatos);

            GestorMuestrasSinStock.Aplicar(candidatos, Decidir);

            // NestoAPI#542: los pedidos que se facturan «todo ahora» convierten lo que falta en Recoger, antes
            // de que las reglas de abajo decidan qué sale.
            GestorFacturarTodoAhora.Aplicar(candidatos);

            // NestoAPI#593 (c4): la línea del cheque regalo solo sale en la entrega con la que se supera el mínimo
            GestorReservasStock.ReservarChequesRegalo(candidatos);

            // NestoAPI#613: y la del cupón de evento, en la que con lo entregado se llega al doble del cupón
            GestorReservasStock.ReservarCupones(candidatos);

            // Recorrer Candidatos (quitamos los que no tienen que salir). Novedades 1302: por número de pedido, que es el orden en
            // que se reparte el saldo a favor de los pedidos PRE de un mismo cliente.
            // Sugerencia 1340: los pedidos en modo 6 que esperan a algo se deciden DESPUÉS, cuando ya se sabe si lo suyo sale; los portes de
            // los que pueden viajar con ellos, al final, sumando lo que viaja junto (una sola vez).
            List<PedidoPicking> enOrden = RepartoSaldoAFavorPrepago.EnOrden(candidatos).ToList();
            var portesAplazados = new List<PedidoPicking>();
            foreach (PedidoPicking pedido in enOrden.Where(p => !JuntoConPendientePicking.EsperaAlgo(p)))
            {
                if (!DecidirSiSale(pedido))
                {
                    pedido.Borrar = true;
                    // NestoAPI#608: el motivo, también en los picking de varios pedidos
                    System.Diagnostics.Trace.WriteLine($"[Picking#608] Pedido {pedido.Id} no sale: {pedido.MotivoNoSale}");
                }
                else if (JuntoConPendientePicking.PuedeIrConUnModo6(pedido, candidatos))
                {
                    portesAplazados.Add(pedido);
                }
                else
                {
                    if (!soloDecidir && pedido.hayQueSumarPortes())
                    {
                        GeneradorPortes generadorPortes = new GeneradorPortes(db, pedido);
                        generadorPortes.Ejecutar();
                    };
                }
            }
            foreach (PedidoPicking pedido in enOrden.Where(JuntoConPendientePicking.EsperaAlgo))
            {
                JuntoConPendientePicking.MarcarEsperasFinales(pedido, candidatos);
                if (!DecidirSiSale(pedido))
                {
                    pedido.Borrar = true;
                    System.Diagnostics.Trace.WriteLine($"[Picking#608] Pedido {pedido.Id} no sale: {pedido.MotivoNoSale}");
                }
                else
                {
                    portesAplazados.Add(pedido);
                }
            }
            if (soloDecidir)
            {
                DejarDecidido();
                return;
            }
            JuntoConPendientePicking.PortesDeLosAplazados(portesAplazados, candidatos, p => new GeneradorPortes(db, p).Ejecutar());

            // 27/10/26 (Carlos): las muestras quitadas de los pedidos que salen, fuera del pedido en BD (con su rastro en
            // Modificaciones y ELMAH). Va antes de los pendientes y del picking, en el mismo SaveChanges del finalizador.
            EscritorMuestrasSinStock.Escribir(db, candidatos.Where(c => !c.Borrar));

            // Actualizar Pendientes
            GeneradorPendientes generadorPendientes = new GeneradorPendientes(db, candidatos);
            generadorPendientes.Ejecutar();

            retenidosPorPrepago = candidatos.Where(c => c.RetenidoPorPrepago).ToList();
            List<PedidoPicking> descartados = candidatos.Where(c => c.Borrar).ToList();
            candidatos.RemoveAll(c => c.Borrar);
            ExplicarDescartados(descartados);

            // Asignar Picking
            AsignadorPicking asignadorPicking = new AsignadorPicking(db, candidatos);
            asignadorPicking.Ejecutar();

            // Finalizar Picking
            modulos.finalizador.Ejecutar(db);
            if (candidatos.Count > 0)
            {
                NumeroPickingGrabado = asignadorPicking.numeroPicking;
                // Lista del día (30/12/26): los que estaban en ella ya han salido. Apagado no hace nada y nunca lanza.
                Infraestructure.Picking.Tandas.MarcaPickingListaDia.PickingGrabado(candidatos, NumeroPickingGrabado);
            }

            // Si no se ha asignado picking a nada, damos error de NEGOCIO (400, no 500):
            // es un resultado esperable (sin stock o nada que sacar), no un fallo del sistema.
            // 01/10/26: si lo que lo ha dejado vacío es el cierre del cliente, se dice (y el correo de #362, que iba
            // después de este punto, sale antes de cortar).
            if (candidatos.Count == 0)
            {
                AvisarYLanzarSinPicking(descartados);
            }

            // Carlos 26/11/26: a quien tenga abierto cada pedido que ha cogido picking, que lo que ha cambiado es el picking (y quién).
            // En segundo plano y solo si alguien lo tiene abierto; nunca lanza.
            AvisarPickingSacado(candidatos, Usuario);

            // Mandamos el correo con los pedidos que van por debajo del margen
            GestorMargenes gestor = new GestorMargenes();
            gestor.Rellenar(asignadorPicking.numeroPicking);
            gestor.enviarCorreo();
            // NestoAPI#665: a los comerciales de cada pedido (estética/peluquería según sus líneas)
            GestorPrepagos.EnviarCorreo(retenidosPorPrepago, new Infraestructure.PedidosVenta.LectorComercialesPedido(db));
            // NestoAPI#362: un pedido que no sale sin decir por qué parece un cuelgue
            GestorDiasEnServir.EnviarCorreo(sinSalirPorCierreCliente, diaEntregaPicking);
            // NestoAPI#253: aviso con importe a vendedor y usuario para los pedidos con la casilla
            // marcada. Sugerencia 1696: y, sin la casilla, a los que ya tuvieron una entrega y ahora sale lo que quedaba
            // pendiente; un solo aviso por pedido. Nunca lanza (un fallo de correo no debe romper el picking).
            List<AvisoPicking> avisos = GestorAvisosPicking.Preparar(candidatos, GestorAvisosPicking.InterruptorLoPendiente);
            GestorAvisosPicking.EnviarCorreos(avisos,
                vendedor => db.Vendedores.FirstOrDefault(v => v.Empresa == Constantes.Empresas.EMPRESA_POR_DEFECTO && v.Número == vendedor)?.Mail?.Trim());
            // NestoAPI#555: y a la campana de Nesto / push de NestoApp del usuario del pedido, en segundo
            // plano (la push va por Firebase y no debe alargar el picking, que corre en exclusiva).
            if (avisos.Any())
            {
                _ = System.Threading.Tasks.Task.Run(() => GestorAvisosPicking.AvisarEnAplicaciones(avisos,
                    new Infraestructure.Notificaciones.ServicioNotificacionesPush()));
            }
            // 27/10/26 (Carlos): y al usuario de cada pedido al que se le ha quitado una muestra sin stock, para que lo sepa
            // (y se lo diga al cliente). También en segundo plano.
            List<PedidoPicking> conMuestrasQuitadas = candidatos?.Where(c => c != null && c.MuestrasQuitadas != null && c.MuestrasQuitadas.Any()).ToList();
            if (conMuestrasQuitadas != null && conMuestrasQuitadas.Any())
            {
                _ = System.Threading.Tasks.Task.Run(() => GestorMuestrasSinStock.Avisar(conMuestrasQuitadas,
                    new Infraestructure.Notificaciones.ServicioNotificacionesPush()));
            }

        }

        private void AvisarYLanzarSinPicking(List<PedidoPicking> descartados)
        {
            NadaQueSacar = true;
            if (sinSalirPorCierreCliente.Count > 0)
            {
                try
                {
                    GestorDiasEnServir.EnviarCorreo(sinSalirPorCierreCliente, diaEntregaPicking);
                }
                catch (Exception)
                {
                    // Un fallo de correo no debe tapar el motivo
                }
            }
            throw ErrorSinPicking(descartados);
        }

        /// <summary>
        /// Lista del día (30/12/26), al congelar: lo que NO sale se trata como siempre (pasa a pendiente o a en curso, y sus correos); lo que sale
        /// se queda como está hasta su tanda. Si no sale nada, el mismo error que el picking de cierre.
        /// </summary>
        private void DejarDecidido()
        {
            retenidosPorPrepago = candidatos.Where(c => c.RetenidoPorPrepago).ToList();
            List<PedidoPicking> descartados = candidatos.Where(c => c.Borrar).ToList();
            new GeneradorPendientes(db, descartados).Ejecutar();
            _ = candidatos.RemoveAll(c => c.Borrar);
            modulos.finalizador.Ejecutar(db);
            if (candidatos.Count == 0)
            {
                AvisarYLanzarSinPicking(descartados);
            }
            GestorPrepagos.EnviarCorreo(retenidosPorPrepago, new Infraestructure.PedidosVenta.LectorComercialesPedido(db));
            GestorDiasEnServir.EnviarCorreo(sinSalirPorCierreCliente, diaEntregaPicking);
        }

        /// <summary>Tandas (30/12/26): el motivo de cada descartado, para apuntarlo en la lista del día.</summary>
        private void ExplicarDescartados(List<PedidoPicking> descartados)
        {
            if (!explicarDescartados)
            {
                return;
            }
            foreach (PedidoPicking pedido in descartados)
            {
                MotivosDescartados[new Infraestructure.Picking.Tandas.ClavePedido(pedido.Empresa, pedido.Id)] = pedido.DiaEntregaRetiradoPorCierre.HasValue
                    ? $"El pedido {pedido.Id} no sale: el cliente cierra el {pedido.DiaEntregaRetiradoPorCierre.Value:dd/MM/yyyy}, el día en que se entregaría."
                    : Explicar(pedido, pedido.Empresa?.Trim())?.Message;
            }
        }

        /// <summary>Carlos 26/11/26: «pedidoCambiado» con Motivo «PickingSacado» a quien tenga abierto cada pedido. Nunca lanza.</summary>
        internal static void AvisarPickingSacado(IEnumerable<PedidoPicking> pedidos, string usuario)
        {
            try
            {
                foreach (PedidoPicking pedido in (pedidos ?? Enumerable.Empty<PedidoPicking>()).Where(p => p != null)
                    .GroupBy(p => (p.Empresa?.Trim(), p.Id)).Select(g => g.First()))
                {
                    Infraestructure.PedidosVenta.AvisoPedidoCambiado.PorPicking(pedido.Empresa, pedido.Id,
                        string.IsNullOrWhiteSpace(usuario) ? USUARIO_POR_DEFECTO : usuario,
                        Infraestructure.PedidosVenta.AvisoPedidoCambiado.MOTIVO_PICKING_SACADO);
                }
            }
            catch (Exception)
            {
                // nunca rompe el picking
            }
        }

        /// <summary>
        /// La decisión de siempre (saleEnPicking, que le quede alguna línea y que haya stock de algo), dejando en
        /// <see cref="PedidoPicking.MotivoNoSale"/> por qué no sale (NestoAPI#608). No cambia ninguna regla.
        /// </summary>
        internal static bool DecidirSiSale(PedidoPicking pedido)
        {
            bool sale = Decidir(pedido);
            if (!sale)
            {
                // Novedades 1302: si no sale, lo que se llevaba del saldo a favor queda para el siguiente pedido PRE del cliente
                pedido.SoltarSaldoAFavor();
            }
            pedido.LineasQueFaltanAlDecidir = sale ? null : ExplicadorPedidoSinPicking.LineasQueFaltan(pedido);
            return sale;
        }

        /// <summary>La decisión sin más (también la ensaya GestorMuestrasSinStock sobre el pedido sin sus muestras).</summary>
        internal static bool Decidir(PedidoPicking pedido)
        {
            if (!pedido.saleEnPicking())
            {
                return false;
            }
            if (pedido.Lineas.Count == 0)
            {
                pedido.MotivoNoSale = MotivoNoSalePicking.SinLineas;
                return false;
            }
            if (!new GestorStocksPicking(pedido).HayStockDeAlgo())
            {
                pedido.MotivoNoSale = MotivoNoSalePicking.SinStockDePago;
                return false;
            }
            return true;
        }

        /// <summary>
        /// El error cuando no sale nada. Manda el cierre del cliente (01/10/26); si no, en el picking de UN pedido,
        /// el motivo concreto (NestoAPI#608); si no, el genérico de stock.
        /// </summary>
        private Infraestructure.Exceptions.NestoBusinessException ErrorSinPicking(List<PedidoPicking> descartados)
        {
            if (sinSalirPorCierreCliente.Count == 0 && descartados != null)
            {
                // Novedades 1164 (10/11/26): en el de VARIOS pedidos, el resumen por motivo; con uno solo descartado, su motivo
                // concreto detrás de «No hay ningún pedido que pueda salir ahora.»
                if (!pedidoUnico.HasValue && descartados.Count > 0)
                {
                    var explicacionUnico = descartados.Count == 1 ? Explicar(descartados[0], descartados[0].Empresa?.Trim()) : null;
                    return ExplicadorPedidoSinPicking.ErrorNadaQueSacar(descartados, explicacionUnico);
                }
                List<PedidoPicking> aExplicar = pedidoUnico.HasValue
                    ? descartados.Where(p => p.Id == pedidoUnico.Value).ToList()
                    : new List<PedidoPicking>();
                var errores = new List<Infraestructure.Exceptions.NestoBusinessException>();
                foreach (PedidoPicking pedido in aExplicar)
                {
                    var error = Explicar(pedido, empresaPedidoUnico);
                    if (error != null)
                    {
                        errores.Add(error);
                    }
                }
                var combinado = ExplicadorPedidoSinPicking.ErrorVarios(errores);
                if (combinado != null)
                {
                    return combinado;
                }
            }
            return GestorDiasEnServir.ErrorSinPicking(sinSalirPorCierreCliente, diaEntregaPicking);
        }

        /// <summary>El motivo concreto de un pedido (NestoAPI#608), o null si no hay nada concreto que decir o falla la consulta.</summary>
        private Infraestructure.Exceptions.NestoBusinessException Explicar(PedidoPicking pedido, string empresa)
        {
            try
            {
                List<string> productos = ExplicadorPedidoSinPicking.ProductosANombrar(pedido);
                return ExplicadorPedidoSinPicking.Error(pedido,
                    NombresProductos(empresa, productos), ComprasPendientes(empresa, productos));
            }
            catch (Exception ex)
            {
                // Explicar es cortesía: si falla la consulta, el mensaje de siempre
                System.Diagnostics.Trace.WriteLine($"[Picking#608] No se pudo explicar el pedido {pedido.Id}: {ex.Message}");
                return null;
            }
        }

        private Dictionary<string, string> NombresProductos(string empresa, List<string> productos)
        {
            if (productos.Count == 0)
            {
                return new Dictionary<string, string>();
            }
            return db.Productos
                .Where(p => p.Empresa == empresa && productos.Contains(p.Número))
                .Select(p => new { p.Número, p.Nombre })
                .ToList()
                .GroupBy(p => p.Número.Trim())
                .ToDictionary(g => g.Key, g => g.First().Nombre?.Trim());
        }

        /// <summary>El primer pedido a proveedor enviado y sin recibir de cada producto (mismo filtro que la sombra del modo de servicio).</summary>
        private Dictionary<string, CompraPendientePicking> ComprasPendientes(string empresa, List<string> productos)
        {
            return ComprasPendientes(db, empresa, productos);
        }

        /// <summary>Lo mismo con cualquier contexto (Novedades 1228: el aviso de faltas al terminar el picking).</summary>
        internal static Dictionary<string, CompraPendientePicking> ComprasPendientes(NVEntities db, string empresa, List<string> productos)
        {
            if (productos == null || productos.Count == 0)
            {
                return new Dictionary<string, CompraPendientePicking>();
            }
            string espejo = Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO;
            return db.LinPedidoCmps
                .Where(c => (c.Empresa == empresa || c.Empresa == espejo) && productos.Contains(c.Producto)
                    && (c.Estado == Constantes.EstadosLineaVenta.PENDIENTE || c.Estado == Constantes.EstadosLineaVenta.EN_CURSO) && c.Enviado)
                .Select(c => new { c.Producto, c.Número, c.FechaRecepción })
                .ToList()
                .GroupBy(c => c.Producto.Trim())
                .ToDictionary(g => g.Key, g =>
                {
                    var primera = g.OrderBy(c => c.FechaRecepción ?? DateTime.MaxValue).ThenBy(c => c.Número).First();
                    return new CompraPendientePicking { Pedido = primera.Número, FechaPrevista = primera.FechaRecepción };
                });
        }

        /// <summary>Horizonte del picking interactivo según el reloj y la hora de corte de la empresa.</summary>
        private static DateTime FechaPickingAhora(string empresa)
        {
            return CalcularFechaPicking(DateTime.Now, HoraCortePicking.Leer(empresa));
        }

        /// <summary>
        /// NestoAPI#361: ¿el instante dado está ya pasado el corte del día? Se extrae para poder
        /// testear el límite exacto, que antes vivía enterrado en una comparación con
        /// DateTime.Now y era intestable sin congelar el reloj. El corte es EN PUNTO: con corte a
        /// las 11:00, a las 10:59:59 todavía se sirve hoy. NestoAPI#577: la hora de corte ya no es
        /// un 11 fijo, sale de <see cref="HoraCortePicking.Leer"/>.
        /// </summary>
        internal static bool CorteDelDiaSuperado(DateTime instante, TimeSpan horaCorte)
        {
            return instante.TimeOfDay >= horaCorte;
        }

        /// <summary>
        /// Deduce el horizonte de entrega a partir de la hora. Lo usa el picking INTERACTIVO; el
        /// de cierre recibe el horizonte como dato (ver SacarPicking(DateTime)).
        /// </summary>
        internal static DateTime CalcularFechaPicking(DateTime fechaConHora, TimeSpan horaCorte)
        {
            DateTime fechaSinHora = new DateTime(fechaConHora.Year, fechaConHora.Month, fechaConHora.Day);

            // Si es antes del corte devuelve la fecha de hoy (sin hora)
            if (!CorteDelDiaSuperado(fechaConHora, horaCorte))
            {
                return fechaSinHora;
            }

            // Si es después del corte devolvemos el siguiente día laboral            
            var fechaDevolver = fechaSinHora.AddDays(1);
            while (GestorFestivos.EsFestivo(fechaDevolver, Constantes.Almacenes.ALGETE))
            {
                fechaDevolver = fechaDevolver.AddDays(1);
            }

            return fechaDevolver;
        }        
    }        
}