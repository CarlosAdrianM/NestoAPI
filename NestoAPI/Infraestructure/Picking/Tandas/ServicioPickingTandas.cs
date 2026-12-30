using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Models;
using NestoAPI.Models.Picking;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Transactions;

namespace NestoAPI.Infraestructure.Picking.Tandas
{
    /// <summary>Lo que ha salido al sacar unos pedidos de la lista del día.</summary>
    public class PickingDeTanda
    {
        public List<PedidoPicking> Pedidos { get; set; } = new List<PedidoPicking>();
        public int Picking { get; set; }
        /// <summary>Por qué no ha salido cada uno de los que no han salido.</summary>
        public Dictionary<ClavePedido, string> Motivos { get; set; } = new Dictionary<ClavePedido, string>();
    }

    /// <summary>El picking de verdad (GestorPicking) para las tandas. Sustituible en los tests.</summary>
    public interface IEjecutorPickingTandas
    {
        /// <summary>Todo lo que hace la acción va bajo EL applock del picking.</summary>
        void EnExclusiva(Action accion);
        /// <summary>Los pedidos que el picking de cierre sacaría con ese horizonte, sin asignarles picking. Si no hay ninguno, el error de siempre.</summary>
        List<PedidoPicking> Decidir(DateTime horizonte, string usuario);
        PickingDeTanda Sacar(List<ClavePedido> pedidos, DateTime horizonte, string usuario);
        List<PedidoPicking> SoloOnline(ICollection<string> formasVenta, string usuario);
    }

    public class EjecutorPickingTandas : IEjecutorPickingTandas
    {
        public void EnExclusiva(Action accion)
        {
            using (var db = new NVEntities())
            {
                GestorPicking.EnExclusiva(db, accion);
            }
        }

        // Un gestor nuevo por pasada: su contexto lleva las líneas ya leídas y tocadas de la anterior
        public List<PedidoPicking> Decidir(DateTime horizonte, string usuario)
        {
            GestorPicking gestor = Gestor(usuario);
            gestor.DecidirPicking(horizonte);
            return gestor.PedidosEnPicking();
        }

        public PickingDeTanda Sacar(List<ClavePedido> pedidos, DateTime horizonte, string usuario)
        {
            GestorPicking gestor = Gestor(usuario);
            try
            {
                gestor.SacarPicking(pedidos, horizonte);
            }
            catch (Exception ex) when (gestor.NadaQueSacar)
            {
                System.Diagnostics.Trace.WriteLine($"[Picking por tandas] De la tanda no sale ningún pedido: {ex.Message}");
                return new PickingDeTanda { Motivos = gestor.MotivosDescartados };
            }
            catch (Exception ex) when (gestor.NumeroPickingGrabado > 0)
            {
                // El picking ya está grabado: lo que ha fallado es algún correo o aviso. Los pedidos han salido.
                ElmahHelper.Log(new Exception($"[Picking por tandas] El picking {gestor.NumeroPickingGrabado} se ha sacado, pero ha fallado algo después: {ex.Message}", ex),
                    "Sistema (picking)");
            }
            return new PickingDeTanda { Pedidos = gestor.PedidosEnPicking(), Picking = gestor.NumeroPickingGrabado, Motivos = gestor.MotivosDescartados };
        }

        public List<PedidoPicking> SoloOnline(ICollection<string> formasVenta, string usuario)
        {
            GestorPicking gestor = PickingJobsService.CrearGestor();
            gestor.Usuario = usuario;
            gestor.SacarPickingOnline(formasVenta);
            return gestor.PedidosEnPicking();
        }

        private static GestorPicking Gestor(string usuario)
        {
            GestorPicking gestor = PickingJobsService.CrearGestor();
            gestor.BloqueoYaTomado = true;
            gestor.Usuario = usuario;
            return gestor;
        }
    }

    /// <summary>La respuesta de GET api/Picking/SiguienteTanda.</summary>
    public class ResultadoSiguienteTandaDTO
    {
        public List<PedidoPicking> Pedidos { get; set; } = new List<PedidoPicking>();
        /// <summary>Lo que se enseña (y el correo del picking automático).</summary>
        public string Texto { get; set; }
        /// <summary>Null si no ha salido ninguna.</summary>
        public int? Tanda { get; set; }
        public int? Picking { get; set; }
        public int Unidades { get; set; }
        public int PedidosPendientes { get; set; }
        public int UnidadesPendientes { get; set; }
        /// <summary><see cref="SituacionListaDia"/>.</summary>
        public string EstadoLista { get; set; }
        public List<PedidoSinSalirDTO> SinSalir { get; set; } = new List<PedidoSinSalirDTO>();
    }

    public class PedidoSinSalirDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public bool Urgente { get; set; }
        public string Motivo { get; set; }
    }

    public class TandaSacadaDTO
    {
        public int Tanda { get; set; }
        public int? Picking { get; set; }
        public int Pedidos { get; set; }
        public int Unidades { get; set; }
        public DateTime? Hora { get; set; }
    }

    /// <summary>La respuesta de GET api/Picking/ListaDia.</summary>
    public class ListaDiaPickingDTO
    {
        public DateTime Dia { get; set; }
        public bool Encendido { get; set; }
        /// <summary>«General», «SoloOnline» o «SiguienteTanda» (<see cref="ModosPickingPorDefecto"/>).</summary>
        public string ModoPorDefecto { get; set; }
        /// <summary>La lista de hoy ya se ha hecho (el picking de las 11).</summary>
        public bool Congelada { get; set; }
        /// <summary>
        /// <see cref="SituacionListaDia"/>: «NoToca» (apagado, antes del corte o festivo), «SinCrear» (tendría que estar y no se ha podido hacer),
        /// «EnMarcha» (quedan pedidos por sacar) o «Terminada».
        /// </summary>
        public string EstadoLista { get; set; }
        /// <summary>EstadoLista en una frase, para enseñarla.</summary>
        public string TextoLista { get; set; }
        public int TopeUnidades { get; set; }
        public int PedidosPendientes { get; set; }
        public int UnidadesPendientes { get; set; }
        public int UrgentesPendientes { get; set; }
        public List<int> Pendientes { get; set; } = new List<int>();
        public List<TandaSacadaDTO> Tandas { get; set; } = new List<TandaSacadaDTO>();
        public List<PedidoSinSalirDTO> SinSalir { get; set; } = new List<PedidoSinSalirDTO>();
    }

    /// <summary>GET api/Picking/{empresa}/{pedido}/SaleHoy: lo que hay que saber antes de marcarlo.</summary>
    public class PreguntaSaleHoyDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        /// <summary>El envío que su cliente ya tiene tramitado hoy, o null.</summary>
        public int? Envio { get; set; }
        /// <summary>El aviso de los portes, para enseñarlo en la confirmación. Null sin envío.</summary>
        public string Aviso { get; set; }
    }

    /// <summary>El picking de cierre no ha podido hacer la lista de hoy: no ha quedado nada a medias y el job lo vuelve a intentar.</summary>
    public class ListaDelDiaSinCongelarException : Exception
    {
        public ListaDelDiaSinCongelarException(Exception causa) : base(causa.Message, causa) { }
    }

    public class ResultadoSaleHoyDTO
    {
        public string Empresa { get; set; }
        public int Pedido { get; set; }
        public bool FechaCambiada { get; set; }
        public string Texto { get; set; }
    }

    /// <summary>
    /// Picking por tandas (Carlos 30/12/26, desde el martes 05/01/2027). A las 11 el picking de cierre CONGELA la lista de hoy (los mismos pedidos
    /// que sacaría, con la misma decisión y en el orden en que se les adjudica el stock) y saca la primera tanda; las demás se van pidiendo. Es un
    /// solo picking preparado por partes: lo que llega después de congelar no entra hoy, salvo con «Sale hoy (urgente)».
    /// </summary>
    public class ServicioPickingTandas
    {
        public const string NADA_PENDIENTE = "No queda nada del picking de hoy.";
        public const string LISTA_TODAVIA_NO = "La lista del picking de hoy todavía no está hecha: se hace en el picking de las 11.";
        public const string LISTA_FESTIVO = "Hoy es festivo: no se hace la lista del picking.";
        public const string LISTA_SIN_CREAR = "La lista del picking de hoy no está hecha y no se ha podido hacer ahora. Pulse «Siguiente tanda» para " +
            "volver a intentarlo; si sigue igual, avise a Informática.";
        public const string PRIMERA_YA_SACADA = "La lista de hoy y su primera tanda ya estaban hechas cuando ha llegado el picking automático.";
        /// <summary>Lo que se le da al job de las 11 para llegar: antes, que la lista la haga otra llamada no quiere decir que haya fallado.</summary>
        internal static readonly TimeSpan MARGEN_JOB = TimeSpan.FromMinutes(5);
        public const string MOTIVO_GENERICO = "El picking no lo ha sacado: ya no tiene nada que pueda salir hoy.";
        public const string ERROR_APAGADO = "«Sale hoy (urgente)» todavía no está en marcha. Saque el picking de ese pedido como siempre.";

        private readonly IRepositorioPickingListaDia repositorio;
        private readonly IEjecutorPickingTandas ejecutor;
        private readonly Func<DateTime> ahora;
        private readonly Func<DateTime, bool> esFestivo;
        private readonly Action<string, bool> avisarListaBajoDemanda;

        /// <param name="esFestivo">Por defecto, el calendario de Algete (también sábados y domingos), como el job de las 11.</param>
        /// <param name="avisarListaBajoDemanda">El texto y si hay que avisar a Informática además de dejarlo en ELMAH.</param>
        public ServicioPickingTandas(IRepositorioPickingListaDia repositorio = null, IEjecutorPickingTandas ejecutor = null, Func<DateTime> ahora = null,
            Func<DateTime, bool> esFestivo = null, Action<string, bool> avisarListaBajoDemanda = null)
        {
            this.esFestivo = esFestivo ?? JobsFestivos.EsFestivoAlgete;
            this.avisarListaBajoDemanda = avisarListaBajoDemanda ?? AvisarListaBajoDemanda;
            this.repositorio = repositorio ?? new RepositorioPickingListaDia();
            this.ejecutor = ejecutor ?? new EjecutorPickingTandas();
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        private DateTime Hoy => ahora().Date;

        private bool CorteSuperado => GestorPicking.CorteDelDiaSuperado(ahora(), HoraCortePicking.Leer(Constantes.Empresas.EMPRESA_POR_DEFECTO));

        /// <summary>¿Tendría que estar ya hecha la lista de hoy? Encendido, pasado el corte y en un día en que corre el job de las 11.</summary>
        private bool TocaTenerLista() => PickingTandas.Activo(Hoy) && CorteSuperado && JobsFestivos.EsLaborable(Hoy, esFestivo);

        /// <summary>
        /// NUNCA SIN LISTA (Carlos 30/12/26). Si la lista de hoy tendría que estar y no está (el job de las 11 no corrió o falló), la hace quien la
        /// necesita: lo mismo que el job, bajo el mismo applock y volviendo a mirar dentro, así que dos a la vez no hacen dos. Antes del corte y en
        /// festivo, nada. Deja rastro y avisa una vez: solo puede hacerse una vez al día.
        /// </summary>
        private void AsegurarLista(string usuario)
        {
            if (!TocaTenerLista() || ReglasPickingTandas.EstaCongelada(repositorio.Leer(Hoy)))
            {
                return;
            }
            bool creada = false;
            ejecutor.EnExclusiva(() =>
            {
                List<FilaListaDia> filas = repositorio.Leer(Hoy);
                if (!ReglasPickingTandas.EstaCongelada(filas))
                {
                    _ = Congelar(usuario);
                    creada = true;
                }
            });
            if (!creada)
            {
                return;
            }
            bool elJobYaTendriaQueEstar = ahora() >= Hoy + HoraCortePicking.Leer(Constantes.Empresas.EMPRESA_POR_DEFECTO) + MARGEN_JOB;
            string quien = string.IsNullOrWhiteSpace(usuario) ? "alguien sin identificar" : usuario;
            avisarListaBajoDemanda(elJobYaTendriaQueEstar
                ? $"Lista del día creada bajo demanda porque el job de las 11 no la creó ({ahora():dd/MM/yyyy HH:mm}, al pedirla {quien})."
                : $"Lista del día creada bajo demanda a las {ahora():HH:mm}, antes de que llegara el job de las 11 (al pedirla {quien}).", elJobYaTendriaQueEstar);
        }

        private static void AvisarListaBajoDemanda(string texto, bool avisarInformatica)
        {
            ElmahHelper.Log(new Exception("[Picking por tandas] " + texto), "Sistema (picking)");
            if (avisarInformatica)
            {
                PickingJobsService.CrearAvisador().AvisarListaBajoDemanda(texto);
            }
        }

        /// <summary>
        /// Bajo el applock y sin congelar todavía: decide y guarda la lista de hoy. Devuelve el «no hay nada que sacar» de siempre si no había nada
        /// (la lista queda hecha, vacía); cualquier otro fallo se lanza y no queda nada guardado.
        /// </summary>
        private Exception Congelar(string usuario)
        {
            List<PedidoPicking> salen;
            Exception nadaQueSacar = null;
            try
            {
                salen = ejecutor.Decidir(Hoy, usuario);
            }
            catch (Exception ex) when (AvisadorPickingAutomatico.NoEsUnFallo(ex))
            {
                salen = new List<PedidoPicking>();
                nadaQueSacar = ex;
            }
            repositorio.Congelar(Hoy, ReglasPickingTandas.ConstruirLista(salen), usuario, ahora());
            return nadaQueSacar;
        }

        /// <summary>
        /// El picking de cierre (el job de las 11 y api/Picking/Automatico): congela la lista de hoy, si no lo estaba, y saca la siguiente tanda.
        /// Si no hay nada que sacar, el mismo error que el picking de siempre. Si falla antes de congelar, <see cref="ListaDelDiaSinCongelarException"/>.
        /// </summary>
        /// <param name="delJob">El job de las 11 (y sus reintentos): si alguien ya ha hecho la lista y sacado una tanda, no saca otra.</param>
        public ResultadoSiguienteTandaDTO Cierre(string usuario, bool delJob = false)
        {
            ResultadoSiguienteTandaDTO resultado = null;
            bool congelada = false;
            try
            {
                ejecutor.EnExclusiva(() =>
                {
                    List<FilaListaDia> filas = repositorio.Leer(Hoy);
                    congelada = ReglasPickingTandas.EstaCongelada(filas);
                    if (!congelada)
                    {
                        Exception nadaQueSacar = Congelar(usuario);
                        congelada = true;
                        // Con algo marcado «Sale hoy» antes de las 11, esa es la lista
                        if (nadaQueSacar != null && !filas.Any(f => f.Estado == EstadosListaDia.PENDIENTE))
                        {
                            ExceptionDispatchInfo.Capture(nadaQueSacar).Throw();
                        }
                    }
                    else if (delJob && filas.Any(f => f.Estado == EstadosListaDia.SACADO && f.Tanda.HasValue))
                    {
                        resultado = new ResultadoSiguienteTandaDTO { Texto = PRIMERA_YA_SACADA };
                        return;
                    }
                    resultado = SacarTanda(usuario);
                });
            }
            catch (Exception ex) when (!congelada)
            {
                throw new ListaDelDiaSinCongelarException(ex);
            }
            return resultado;
        }

        public ResultadoSiguienteTandaDTO SiguienteTanda(string usuario)
        {
            AsegurarLista(usuario);
            ResultadoSiguienteTandaDTO resultado = null;
            ejecutor.EnExclusiva(() => resultado = SacarTanda(usuario));
            return resultado;
        }

        /// <summary>
        /// Bajo el applock. Saca la siguiente tanda; si de esa no sale ningún pedido, prueba con la siguiente hasta que salga algo o se acabe la
        /// lista (lo que no sale queda apartado con su motivo y no se vuelve a intentar).
        /// </summary>
        private ResultadoSiguienteTandaDTO SacarTanda(string usuario)
        {
            var resultado = new ResultadoSiguienteTandaDTO();
            // Con el applock en la mano, una fila «EnTanda» solo puede ser de una ejecución que se cortó antes de grabar
            repositorio.RecuperarHuerfanas(Hoy);
            while (resultado.Pedidos.Count == 0)
            {
                List<FilaListaDia> filas = repositorio.Leer(Hoy);
                List<FilaListaDia> tanda = ReglasPickingTandas.SiguienteTanda(filas, PickingTandas.TopeUnidades);
                if (tanda.Count == 0)
                {
                    break;
                }
                int numero = filas.Where(f => f.Estado == EstadosListaDia.SACADO).Select(f => f.Tanda ?? 0).DefaultIfEmpty(0).Max() + 1;
                List<int> ids = tanda.Select(f => f.Id).ToList();
                repositorio.MarcarEnTanda(ids, numero, ahora());
                PickingDeTanda picking;
                try
                {
                    picking = ejecutor.Sacar(tanda.Select(f => f.Clave).ToList(), Hoy, usuario);
                }
                catch
                {
                    repositorio.DevolverAPendiente(ids);
                    throw;
                }
                var salen = new HashSet<ClavePedido>((picking.Pedidos ?? new List<PedidoPicking>()).Select(p => new ClavePedido(p.Empresa, p.Id)));
                List<FilaListaDia> sacadas = tanda.Where(f => salen.Contains(f.Clave)).ToList();
                repositorio.MarcarSacados(sacadas.Select(f => f.Id), picking.Picking);
                foreach (FilaListaDia fila in tanda.Except(sacadas))
                {
                    string motivo = picking.Motivos != null && picking.Motivos.TryGetValue(fila.Clave, out string suyo) && !string.IsNullOrWhiteSpace(suyo)
                        ? suyo
                        : MOTIVO_GENERICO;
                    repositorio.MarcarSinSalir(fila.Id, motivo);
                    resultado.SinSalir.Add(new PedidoSinSalirDTO { Empresa = fila.Empresa, Pedido = fila.Pedido, Urgente = fila.Urgente, Motivo = motivo });
                }
                if (sacadas.Count > 0)
                {
                    resultado.Pedidos = picking.Pedidos;
                    resultado.Tanda = numero;
                    resultado.Picking = picking.Picking;
                    resultado.Unidades = sacadas.Sum(f => f.Unidades);
                }
            }
            List<FilaListaDia> alFinal = repositorio.Leer(Hoy);
            List<FilaListaDia> quedan = alFinal.Where(f => f.Estado == EstadosListaDia.PENDIENTE).ToList();
            resultado.PedidosPendientes = quedan.Count;
            resultado.UnidadesPendientes = quedan.Sum(f => f.Unidades);
            resultado.EstadoLista = Situacion(alFinal);
            resultado.Texto = Texto(resultado);
            if (!resultado.Tanda.HasValue && resultado.SinSalir.Count == 0)
            {
                resultado.Texto = TextoLista(resultado.EstadoLista);
            }
            return resultado;
        }

        /// <summary>LA DISTINCIÓN entre «no queda nada» y «no hay lista» (<see cref="SituacionListaDia"/>).</summary>
        private string Situacion(List<FilaListaDia> filas)
        {
            if (filas.Any(f => f.Estado == EstadosListaDia.PENDIENTE || f.Estado == EstadosListaDia.EN_TANDA))
            {
                return SituacionListaDia.EN_MARCHA;
            }
            if (ReglasPickingTandas.EstaCongelada(filas))
            {
                return SituacionListaDia.TERMINADA;
            }
            return TocaTenerLista() ? SituacionListaDia.SIN_CREAR : SituacionListaDia.NO_TOCA;
        }

        private string TextoLista(string situacion)
        {
            switch (situacion)
            {
                case SituacionListaDia.EN_MARCHA:
                    return "Quedan pedidos de la lista de hoy por sacar.";
                case SituacionListaDia.TERMINADA:
                    return NADA_PENDIENTE;
                case SituacionListaDia.SIN_CREAR:
                    return LISTA_SIN_CREAR;
                default:
                    return !PickingTandas.Activo(Hoy) ? NADA_PENDIENTE : JobsFestivos.EsLaborable(Hoy, esFestivo) ? LISTA_TODAVIA_NO : LISTA_FESTIVO;
            }
        }

        internal static string Texto(ResultadoSiguienteTandaDTO r)
        {
            string texto = r.Tanda.HasValue
                ? $"Tanda {r.Tanda} de la lista de hoy: {ReglasPickingTandas.TextoPedidos(r.Pedidos.Count)}, {ReglasPickingTandas.TextoUnidades(r.Unidades)}. " +
                    (r.PedidosPendientes == 0
                        ? "No queda nada más por sacar."
                        : $"{(r.PedidosPendientes == 1 ? "Queda" : "Quedan")} {ReglasPickingTandas.TextoPedidos(r.PedidosPendientes)} " +
                            $"({ReglasPickingTandas.TextoUnidades(r.UnidadesPendientes)}) por sacar en las siguientes tandas.")
                : NADA_PENDIENTE;
            return r.SinSalir.Count == 0
                ? texto
                : texto + Environment.NewLine + (r.SinSalir.Count == 1 ? "No ha salido:" : "No han salido:") + Environment.NewLine +
                    string.Join(Environment.NewLine, r.SinSalir.Select(s => $"- {s.Pedido}: {s.Motivo}"));
        }

        public List<PedidoPicking> SoloOnline(string usuario) => ejecutor.SoloOnline(PickingTandas.FormasVentaOnline, usuario);

        /// <summary>GET api/Picking a secas con el interruptor encendido (Nesto sin actualizar): la siguiente tanda si queda lista; si no, solo online.</summary>
        public List<PedidoPicking> SinParametros(string usuario)
        {
            AsegurarLista(usuario);
            return repositorio.Leer(Hoy).Any(f => f.Estado == EstadosListaDia.PENDIENTE) ? SiguienteTanda(usuario).Pedidos : SoloOnline(usuario);
        }

        /// <summary>
        /// Cómo va la lista de hoy. No saca nada, pero si tendría que estar hecha y no lo está, la hace (<see cref="AsegurarLista"/>). Si ni así se
        /// puede, no falla: lo dice (<see cref="SituacionListaDia.SIN_CREAR"/>).
        /// </summary>
        public ListaDiaPickingDTO Lista(string usuario = null)
        {
            bool activo = PickingTandas.Activo(Hoy);
            AsegurarListaSinFallar(usuario);
            List<FilaListaDia> filas = activo ? repositorio.Leer(Hoy) : new List<FilaListaDia>();
            List<FilaListaDia> pendientes = filas.Where(f => f.Estado == EstadosListaDia.PENDIENTE)
                .OrderByDescending(f => f.Urgente).ThenBy(f => f.Orden).ThenBy(f => f.Id).ToList();
            string situacion = Situacion(filas);
            return new ListaDiaPickingDTO
            {
                Dia = Hoy,
                Encendido = activo,
                ModoPorDefecto = ReglasPickingTandas.ModoPorDefecto(activo, CorteSuperado, filas, situacion == SituacionListaDia.SIN_CREAR),
                Congelada = ReglasPickingTandas.EstaCongelada(filas),
                EstadoLista = situacion,
                TextoLista = TextoLista(situacion),
                TopeUnidades = PickingTandas.TopeUnidades,
                PedidosPendientes = pendientes.Count,
                UnidadesPendientes = pendientes.Sum(f => f.Unidades),
                UrgentesPendientes = pendientes.Count(f => f.Urgente),
                Pendientes = pendientes.Select(f => f.Pedido).ToList(),
                Tandas = filas.Where(f => f.Estado == EstadosListaDia.SACADO && f.Tanda.HasValue).GroupBy(f => f.Tanda.Value).OrderBy(g => g.Key)
                    .Select(g => new TandaSacadaDTO
                    {
                        Tanda = g.Key,
                        Picking = g.Max(f => f.Picking),
                        Pedidos = g.Count(),
                        Unidades = g.Sum(f => f.Unidades),
                        Hora = g.Min(f => f.FechaTanda)
                    }).ToList(),
                SinSalir = filas.Where(f => f.Estado == EstadosListaDia.SIN_SALIR)
                    .Select(f => new PedidoSinSalirDTO { Empresa = f.Empresa, Pedido = f.Pedido, Urgente = f.Urgente, Motivo = f.Motivo }).ToList()
            };
        }

        private void AsegurarListaSinFallar(string usuario)
        {
            try
            {
                AsegurarLista(usuario);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Picking por tandas] La lista de hoy no estaba hecha y no se ha podido hacer: {ex.Message}", ex), "Sistema (picking)");
            }
        }

        /// <summary>¿Está ese pedido en la lista ya congelada de ese día y todavía sin picking? Para la ampliación. Apagado, no.</summary>
        internal static bool EsperaSuTanda(string empresa, int pedido, DateTime dia)
        {
            // Puede venir de dentro de la transacción de otro (unir pedidos): esta lectura va por su cuenta
            using (new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
            {
                return PickingTandas.Activo(dia) && EsperaSuTanda(new RepositorioPickingListaDia().Leer(dia), new ClavePedido(empresa, pedido));
            }
        }

        internal static bool EsperaSuTanda(List<FilaListaDia> filas, ClavePedido pedido)
            => ReglasPickingTandas.EstaCongelada(filas) && filas.Any(f => f.Clave.Equals(pedido) && f.Estado == EstadosListaDia.PENDIENTE);

        /// <summary>Antes de marcarlo: si su cliente ya tiene hoy un envío tramitado, que saldrá aparte con portes si no cabe. Nunca lanza.</summary>
        public PreguntaSaleHoyDTO PreguntaSaleHoy(string empresa, int pedido)
        {
            var pregunta = new PreguntaSaleHoyDTO { Empresa = empresa?.Trim(), Pedido = pedido };
            try
            {
                pregunta.Envio = PickingTandas.Activo(Hoy) ? repositorio.EnvioDeHoyDelCliente(empresa, pedido, Hoy) : null;
                pregunta.Aviso = pregunta.Envio.HasValue ? PedidosVenta.TextosPortesAmpliacion.SaleHoy(pregunta.Envio.Value) : null;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Picking por tandas] No se ha podido mirar si el cliente del pedido {pedido} ya tiene un envío hoy: {ex.Message}", ex));
            }
            return pregunta;
        }

        /// <summary>
        /// «Sale hoy (urgente)»: el pedido entra en la lista de hoy y sale en la siguiente tanda. Si alguna línea tenía fecha de entrega posterior,
        /// pasa a hoy con un UPDATE directo: por el PUT del pedido, FechaEntregaAjustada la devolvería al siguiente laborable pasadas las 11.
        /// </summary>
        public ResultadoSaleHoyDTO SaleHoy(string empresa, int pedido, string usuario)
        {
            if (!PickingTandas.Activo(Hoy))
            {
                throw Error(ERROR_APAGADO, "SALE_HOY_APAGADO", empresa, pedido, HttpStatusCode.Conflict);
            }
            PedidoSaleHoy datos = repositorio.LeerPedido(empresa, pedido, Hoy);
            if (datos == null)
            {
                throw Error($"No existe el pedido {pedido} en la empresa {empresa?.Trim()}.", "SALE_HOY_NO_EXISTE", empresa, pedido, HttpStatusCode.NotFound);
            }
            if (datos.LineasSinPicking == 0)
            {
                throw Error($"El pedido {pedido} no tiene nada pendiente de picking en Algete.", "SALE_HOY_NADA_PENDIENTE", empresa, pedido, HttpStatusCode.BadRequest);
            }
            // Después del corte sin lista: primero la lista (si no se puede, el urgente se marca igual y la hará la siguiente tanda)
            AsegurarListaSinFallar(usuario);
            bool cambiaFecha = datos.LineasConFechaPosterior > 0;
            repositorio.SaleHoy(datos, Hoy, usuario, ahora(), JsonConvert.SerializeObject(new
            {
                Empresa = datos.Empresa?.Trim(),
                datos.Pedido,
                Dia = Hoy.ToString("yyyy-MM-dd"),
                datos.Unidades,
                LineasPasadasAHoy = datos.LineasConFechaPosterior,
                Usuario = usuario
            }));
            return new ResultadoSaleHoyDTO
            {
                Empresa = datos.Empresa?.Trim(),
                Pedido = pedido,
                FechaCambiada = cambiaFecha,
                Texto = $"El pedido {pedido} sale hoy: irá en la siguiente tanda." +
                    (cambiaFecha ? " Se le ha puesto la fecha de entrega de hoy." : string.Empty)
            };
        }

        private static NestoBusinessException Error(string mensaje, string codigo, string empresa, int pedido, HttpStatusCode estado)
            => new NestoBusinessException(mensaje, new ErrorContext { ErrorCode = codigo, Empresa = empresa?.Trim(), Pedido = pedido }) { StatusCode = estado };
    }

    /// <summary>
    /// El gancho de TODO picking que se graba (el de un pedido, el de un cliente, el de rutas, solo online y las tandas): los pedidos que estaban
    /// en la lista de hoy quedan sacados, y así no vuelven a salir en una tanda.
    /// </summary>
    public static class MarcaPickingListaDia
    {
        internal static Func<IRepositorioPickingListaDia> CrearRepositorio { get; set; } = () => new RepositorioPickingListaDia();

        /// <summary>Apagado, nada. Nunca lanza: el picking ya está grabado.</summary>
        public static void PickingGrabado(IEnumerable<PedidoPicking> pedidos, int picking)
        {
            try
            {
                // Puede venir de dentro de la transacción de otro (ampliación aceptada por Almacén): esto va por su cuenta
                using (new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
                {
                    if (PickingTandas.Activo(DateTime.Today))
                    {
                        CrearRepositorio().MarcarSacadosPorPedido(DateTime.Today, pedidos.Select(p => new ClavePedido(p.Empresa, p.Id)).Distinct().ToList(),
                            picking, DateTime.Now);
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Picking por tandas] El picking {picking} se ha sacado, pero no se ha podido marcar en la lista del día: {ex.Message}", ex),
                    "Sistema (picking)");
            }
        }
    }
}
