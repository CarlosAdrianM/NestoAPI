using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.Informes;
using NestoAPI.Infraestructure.Pagos;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using NestoAPI.Models.Informes;
using NestoAPI.Models.Pagos;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>Lo que el servicio lee y escribe, detrás de una interfaz para probar las reglas sin BD.</summary>
    public interface IRepositorioRepartoPropio
    {
        /// <summary>¿Se ha lanzado Scripts/Issue739_RepartoPropio.sql (tabla EnviosAgenciaPruebasEntrega)?</summary>
        bool ScriptAplicado();
        /// <summary>
        /// Envíos de la agencia 14 en estado Tramitado o Incidentado con día de reparto en [desde, hasta). NestoAPI#831: el día de
        /// reparto es FechaEntrega (sin ella, Fecha): <see cref="FechaRepartoPropio.DeEnvio"/>.
        /// </summary>
        Task<List<EnviosAgencia>> LeerEnviosEnReparto(DateTime desde, DateTime hasta);
        /// <summary>El envío, con su agencia (cuenta de caja) y su empresa, para modificarlo. Null si no existe.</summary>
        Task<EnviosAgencia> LeerEnvio(int numero);
        Task<PruebaEntregaReparto> LeerPorClave(Guid clave);
        /// <summary>La última entrega registrada del envío (sin la firma), o null.</summary>
        Task<PruebaEntregaReparto> LeerUltimaEntrega(int envio);
        /// <summary>La firma de la última entrega con firma (en el blob o en la columna), o null.</summary>
        Task<FirmaGuardadaReparto> LeerFirma(int envio);
        /// <summary>NestoAPI#770: ¿se ha lanzado Scripts/Issue770_FirmasBlob.sql (columna RutaBlob)?</summary>
        bool TieneRutaBlob();
        /// <summary>NestoAPI#770: la firma ya está en el blob: RutaBlob = <paramref name="rutaBlob"/> y Firma = NULL.</summary>
        Task GuardarRutaBlob(int idPrueba, string rutaBlob);
        /// <summary>NestoAPI#770: cuántas pruebas tienen aún la firma en la columna.</summary>
        Task<int> ContarFirmasEnColumna();
        /// <summary>NestoAPI#770: las primeras <paramref name="maximo"/> con la firma en la columna (por Id), con la empresa del envío.</summary>
        Task<List<FirmaGuardadaReparto>> LeerFirmasEnColumna(int maximo);
        /// <summary>
        /// En UNA transacción: contabiliza el reembolso cobrado (si <paramref name="importeAContabilizar"/> tiene valor, por la
        /// puerta de siempre, TramitacionEnviosService.ContabilizarReembolsoAsync), inserta la prueba con su asiento, la historia
        /// y el cambio de estado del envío. O todo o nada. Devuelve el asiento (0 sin contabilizar) y deja en prueba.Id el de la fila.
        /// </summary>
        /// <exception cref="ClaveIdempotenciaRepetidaException">Otra petición ya registró esa clave.</exception>
        Task<int> Registrar(PruebaEntregaReparto prueba, byte[] firma, EnviosAgencia envio, IList<EnvioHistoria> historia,
            decimal? importeAContabilizar, string usuario);
        /// <summary>
        /// NestoAPI#807: la empresa del cobro de cada envío (y la factura que liquida) según el extracto del cliente
        /// (<see cref="EmpresaDelCobroReparto.DeEnvio"/>), con unas pocas consultas para toda la lista. Por número de envío.
        /// </summary>
        Task<Dictionary<int, CobroEnvioReparto>> LeerCobrosDeEnvios(IReadOnlyCollection<EnviosAgencia> envios);
    }

    /// <summary>La clave de idempotencia ya está en la tabla (dos peticiones a la vez con la misma clave).</summary>
    public class ClaveIdempotenciaRepetidaException : Exception
    {
        public ClaveIdempotenciaRepetidaException(Exception interior) : base("Clave de idempotencia repetida.", interior) { }
    }

    public enum TipoResultadoReparto
    {
        Ok,
        SinContenido,
        Invalido,
        NoEncontrado,
        Conflicto,
        /// <summary>Carlos 20/11/26: falta un script (los endpoints nuevos dan 503).</summary>
        NoDisponible,
        /// <summary>Caso 930553 (26/11/26): el usuario puede usar el reparto, pero no esto (403 con el Mensaje).</summary>
        Prohibido
    }

    public class ResultadoReparto<T>
    {
        public TipoResultadoReparto Tipo { get; set; }
        public T Contenido { get; set; }
        /// <summary>Para el usuario, de usted.</summary>
        public string Mensaje { get; set; }
        /// <summary>Ariadna#63: código del error para la app (va en error.code). Null: el error de siempre ({ Message }).</summary>
        public string Codigo { get; set; }
        /// <summary>Ariadna#63: datos del error para la app (van en error.details, p. ej. { repartidor }).</summary>
        public object Detalles { get; set; }

        public static ResultadoReparto<T> Bien(T contenido) => new ResultadoReparto<T> { Tipo = TipoResultadoReparto.Ok, Contenido = contenido };
        public static ResultadoReparto<T> Vacio() => new ResultadoReparto<T> { Tipo = TipoResultadoReparto.SinContenido };
        public static ResultadoReparto<T> Mal(TipoResultadoReparto tipo, string mensaje) => new ResultadoReparto<T> { Tipo = tipo, Mensaje = mensaje };
    }

    /// <summary>
    /// NestoAPI#739: las reglas de api/RepartoPropio (contrato en el comentario de la issue del 29/10/26 y cambios de Carlos del
    /// mismo día). La entrega es por ENVÍO; idempotente por ClaveIdempotencia (Ariadna reintenta desde su cola sin cobertura).
    /// Entregar e incidentar cambian el estado del envío con la misma regla que el seguimiento de las agencias
    /// (<see cref="SeguimientoEnviosJobsService.AplicarSeguimiento"/>), quedan en EnviosHistoria y una incidencia nueva avisa a los
    /// comerciales como las de las agencias (#666). El reembolso del reparto propio se contabiliza AL ENTREGAR (lo cobrado, contra
    /// la caja del usuario que entrega: su parámetro CajaDefecto, nunca la CuentaReembolsos de la agencia 14). La firma y el DNI solo van a EnviosAgenciaPruebasEntrega: nunca a ELMAH ni a los
    /// mensajes ni a la historia.
    /// </summary>
    public partial class ServicioRepartoPropio
    {
        public const string MENSAJE_FALTA_SCRIPT = "Falta lanzar el script Scripts/Issue739_RepartoPropio.sql (reparto propio): " +
            "hasta entonces no se pueden registrar entregas ni incidencias. Avise a Informática.";
        public const string MENSAJE_SIN_CAJA = "No tiene caja asignada (parámetro CajaDefecto): pida a Administración que se la ponga " +
            "para poder cobrar reembolsos.";
        /// <summary>El mismo parámetro de usuario que usa Nesto en la ventana de Cajas (Parametros.Claves.CajaDefecto).</summary>
        public const string PARAMETRO_CAJA = "CajaDefecto";
        public const string MENSAJE_SIN_DATAFONO = "Sin datáfono: use Efectivo o Enlace.";
        internal const int DIAS_ATRAS_LISTA = 30;
        internal const int MAXIMO_RECEPTOR = 100;
        internal const int MAXIMO_DNI = 20;
        internal const int MAXIMO_TEXTO = 1000;
        internal const int MAXIMO_FIRMA_BYTES = 1024 * 1024;
        internal const string DETALLE_ENTREGADO = "Entregado (reparto propio)";
        private static readonly byte[] CabeceraPng = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        private static readonly Dictionary<string, string> Motivos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { IncidenciaRepartoDTO.AUSENTE, "Ausente" },
            { IncidenciaRepartoDTO.DIRECCION_INCORRECTA, "Dirección incorrecta" },
            { IncidenciaRepartoDTO.RECHAZADO, "Rechazado" },
            { IncidenciaRepartoDTO.FALTAN_BULTOS, "Faltan bultos" },
            { IncidenciaRepartoDTO.NADA_QUE_RECOGER, "No había nada que recoger" },
            { IncidenciaRepartoDTO.OTRO, "Otro" },
            { IncidenciaRepartoDTO.REEMBOLSO_NO_COBRADO, "Reembolso no cobrado" }
        };

        private static readonly string[] Cobros =
        {
            PruebaEntregaReparto.COBRO_EFECTIVO, PruebaEntregaReparto.COBRO_ENLACE, PruebaEntregaReparto.COBRO_NO_COBRADO
        };

        private readonly IRepositorioRepartoPropio repositorio;
        private readonly Func<DateTime> ahora;
        private readonly Func<EnviosAgencia, Task> avisarIncidencia;
        private readonly ILectorParametrosUsuario parametros;
        private readonly Func<IServicioPagos> pagos;
        private readonly Func<IInformesService> informes;
        /// <summary>Ariadna#63: la carga de la furgoneta (EnviosAgenciaCargaBultos). Null: no hay carga (Envios sin repartidor).</summary>
        private readonly IRepositorioCargaFurgoneta carga;

        /// <summary>NestoAPI#759: notas, orden, reposiciones y avisos de las paradas (vacío: como antes del corte 3).</summary>
        private readonly DependenciasParadasReparto paradas;

        /// <param name="carga">Ariadna#63: quién lleva cada envío y qué bultos ha cargado. Null: como antes de la carga.</param>
        /// <param name="paradas">NestoAPI#759: lo de las paradas (notas, orden, reposiciones, SignalR). Null: como antes.</param>
        /// <param name="pagos">Los enlaces de pago (cobro por enlace): el mismo IniciarPago que el enlace que manda Nesto desde el pedido.</param>
        /// <param name="informes">El extracto contable de la caja (MisCobros): el mismo que el de la ventana de Cajas de Nesto.</param>
        public ServicioRepartoPropio(IRepositorioRepartoPropio repositorio, Func<DateTime> ahora = null, Func<EnviosAgencia, Task> avisarIncidencia = null,
            ILectorParametrosUsuario parametros = null, Func<IServicioPagos> pagos = null, Func<IInformesService> informes = null,
            IRepositorioCargaFurgoneta carga = null, DependenciasParadasReparto paradas = null, DependenciasFirmasReparto firmas = null)
        {
            this.firmas = firmas ?? new DependenciasFirmasReparto();
            this.carga = carga;
            this.paradas = paradas ?? new DependenciasParadasReparto();
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.ahora = ahora ?? (() => DateTime.Now);
            this.avisarIncidencia = avisarIncidencia;
            this.parametros = parametros ?? new LectorParametrosUsuario();
            this.pagos = pagos ?? (() => new ServicioPagos(new RedsysService(), new global::NestoAPI.Infraestructure.Contabilidad.ContabilidadService(), new LectorParametrosUsuario()));
            this.informes = informes ?? (() => new InformesService());
        }

        // ---------------------------------------------------------------- lecturas

        /// <summary>
        /// Los envíos en reparto (Tramitado o Incidentado) con día de reparto (NestoAPI#831: FechaEntrega) hasta <paramref name="fecha"/> (hoy por defecto) y desde
        /// 30 días antes: un incidentado de ayer sigue en la lista para reintentarlo. Ariadna#63: con quién lo lleva y cuántos
        /// bultos ha cargado; con <paramref name="soloMios"/>, solo los que lleva <paramref name="usuario"/> (sin el script de la
        /// carga no hay repartidores y se ignora: la lista de siempre). Punto 6 (20/11/26): con soloMios y <paramref name="soloCargados"/>,
        /// solo las que lleva el usuario (sin las de nadie).
        /// </summary>
        public async Task<ResultadoReparto<List<EnvioRepartoDTO>>> Envios(DateTime? fecha, bool soloMios = false, string usuario = null, bool soloCargados = false)
        {
            if (!repositorio.ScriptAplicado())
            {
                return ResultadoReparto<List<EnvioRepartoDTO>>.Mal(TipoResultadoReparto.Invalido, MENSAJE_FALTA_SCRIPT);
            }
            DateTime dia = (fecha ?? ahora()).Date;
            List<EnviosAgencia> envios = await repositorio.LeerEnviosEnReparto(dia.AddDays(-DIAS_ATRAS_LISTA), dia.AddDays(1)).ConfigureAwait(false)
                ?? new List<EnviosAgencia>();
            List<EnvioRepartoDTO> lista = envios
                .Where(e => e.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO && EstadoTexto(e.Estado) != null && e.Estado != Constantes.Agencias.ESTADO_ENTREGADO
                    && FechaRepartoPropio.DeEnvio(e) <= dia) // NestoAPI#831: lo de días siguientes no sale todavía
                .OrderBy(e => e.Fecha).ThenBy(e => e.Numero)
                .Select(e => ADto(e, new EnvioRepartoDTO()))
                .ToList();
            await CompletarEmpresaCobro(lista, envios).ConfigureAwait(false);
            await CompletarNotas(lista).ConfigureAwait(false);
            if (paradas.ServicioTecnico != null)
            {
                await paradas.ServicioTecnico.Completar(lista).ConfigureAwait(false); // NestoAPI#881: nunca lanza
            }
            if (CargaDisponible())
            {
                await CompletarCarga(lista).ConfigureAwait(false);
                if (soloMios)
                {
                    // NestoAPI#759: las suyas y las que no ha cargado nadie (para poder cargarlas). Punto 6: con soloCargados, solo las suyas.
                    lista = lista.Where(e => NucleoParadasReparto.Visible(e.Repartidor, usuario, true, soloCargados)).ToList();
                }
            }
            lista.AddRange((await ParadasReposicionEnReparto(dia).ConfigureAwait(false))
                .Where(p => NucleoParadasReparto.Visible(p.Repartidor, usuario, soloMios, soloCargados)));
            // Sugerencia 1277: los envíos internos entre sedes (recogida en el origen si no es Algete, entrega en el destino)
            lista.AddRange((await ParadasEnviosInternos(dia).ConfigureAwait(false))
                .Where(p => NucleoParadasReparto.Visible(p.Repartidor, usuario, soloMios, soloCargados)));
            await CompletarOrden(lista).ConfigureAwait(false);
            await CompletarCoordenadas(lista).ConfigureAwait(false);
            await CompletarHorarios(lista, dia).ConfigureAwait(false);
            return ResultadoReparto<List<EnvioRepartoDTO>>.Bien(NucleoParadasReparto.Ordenar(lista));
        }

        /// <summary>
        /// La parada de un bulto escaneado: RP{envío}-{N}, NestoAPI#759 NE{pedido}, NR{pedido}, NR{pedido}-{N} y R{traspaso}-{N}
        /// (este, solo si ya está cargado en una parada de reposición).
        /// </summary>
        public async Task<ResultadoReparto<EnvioRepartoBultoDTO>> Bulto(string codigo)
        {
            if (!repositorio.ScriptAplicado())
            {
                return ResultadoReparto<EnvioRepartoBultoDTO>.Mal(TipoResultadoReparto.Invalido, MENSAJE_FALTA_SCRIPT);
            }
            if (ReglasEnviosInternos.TryLeer(codigo, out int envioInterno, out int bultoInterno))
            {
                return await BultoEnvioInterno(envioInterno, bultoInterno).ConfigureAwait(false);
            }
            if (EsCodigoReposicion(codigo, out int traspaso, out int bultoReposicion))
            {
                return await BultoReposicion(traspaso, bultoReposicion).ConfigureAwait(false);
            }
            CodigoParadaResuelto resuelto = await ResolverCodigo(codigo).ConfigureAwait(false);
            if (resuelto.Error.HasValue)
            {
                return ResultadoReparto<EnvioRepartoBultoDTO>.Mal(resuelto.Error.Value, resuelto.Mensaje);
            }
            int numero = resuelto.Envio;
            int bulto = resuelto.Bulto;
            EnviosAgencia envio = await repositorio.LeerEnvio(numero).ConfigureAwait(false);
            if (envio == null || envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                return ResultadoReparto<EnvioRepartoBultoDTO>.Mal(TipoResultadoReparto.NoEncontrado, $"No existe el envío {numero} del reparto propio.");
            }
            if (bulto > Math.Max((int)envio.Bultos, 1))
            {
                return ResultadoReparto<EnvioRepartoBultoDTO>.Mal(TipoResultadoReparto.NoEncontrado,
                    $"El envío {numero} tiene {envio.Bultos} {(envio.Bultos == 1 ? "bulto" : "bultos")}: no existe el bulto {bulto}.");
            }
            if (EstadoTexto(envio.Estado) == null)
            {
                return ResultadoReparto<EnvioRepartoBultoDTO>.Mal(TipoResultadoReparto.Conflicto, NoEstaEnReparto(envio));
            }
            // NestoAPI#831: el de un reparto de otro día (etiqueta sacada antes de tiempo) no se carga hoy
            if (envio.Estado != Constantes.Agencias.ESTADO_ENTREGADO && FechaRepartoPropio.EsDeOtroDia(envio, ahora()))
            {
                return ResultadoReparto<EnvioRepartoBultoDTO>.Mal(TipoResultadoReparto.Conflicto, FechaRepartoPropio.MensajeNoSeCargaHoy(envio));
            }
            EnvioRepartoBultoDTO dto = ADto(envio, new EnvioRepartoBultoDTO());
            dto.Bulto = bulto;
            await CompletarEmpresaCobro(new List<EnvioRepartoDTO> { dto }, new[] { envio }).ConfigureAwait(false);
            await CompletarNotas(new List<EnvioRepartoDTO> { dto }).ConfigureAwait(false);
            if (CargaDisponible())
            {
                await CompletarCarga(new List<EnvioRepartoDTO> { dto }).ConfigureAwait(false);
            }
            await CompletarOrden(new List<EnvioRepartoDTO> { dto }).ConfigureAwait(false);
            await CompletarCoordenadas(new List<EnvioRepartoDTO> { dto }).ConfigureAwait(false);
            await CompletarHorarios(new List<EnvioRepartoDTO> { dto }, ahora().Date).ConfigureAwait(false);
            return ResultadoReparto<EnvioRepartoBultoDTO>.Bien(dto);
        }

        public async Task<ResultadoReparto<PruebaEntregaDTO>> PruebaEntrega(int envioId)
        {
            if (!repositorio.ScriptAplicado())
            {
                return ResultadoReparto<PruebaEntregaDTO>.Mal(TipoResultadoReparto.Invalido, MENSAJE_FALTA_SCRIPT);
            }
            PruebaEntregaReparto prueba = await repositorio.LeerUltimaEntrega(envioId).ConfigureAwait(false);
            if (prueba == null)
            {
                return ResultadoReparto<PruebaEntregaDTO>.Vacio();
            }
            EvaluacionBultosEntrega bultos = await BultosDeLaEntrega(envioId, prueba.Usuario).ConfigureAwait(false);
            return ResultadoReparto<PruebaEntregaDTO>.Bien(new PruebaEntregaDTO
            {
                Bultos = bultos == null ? null : EntregaIncompletaReparto.BultosPrueba(bultos),
                ResumenBultos = bultos == null ? null : EntregaIncompletaReparto.ResumenBultos(bultos),
                EnvioId = prueba.EnvioId,
                FechaHora = prueba.FechaHora,
                Receptor = prueba.Receptor,
                DniReceptor = prueba.DniReceptor,
                CobroReembolso = prueba.CobroReembolso,
                ImporteCobrado = prueba.ImporteCobrado,
                CuentaCaja = prueba.CuentaCaja,
                UrlPago = prueba.UrlPago,
                Usuario = prueba.Usuario,
                TieneFirma = prueba.TieneFirma,
                Latitud = prueba.Latitud,
                Longitud = prueba.Longitud,
                Observaciones = string.IsNullOrWhiteSpace(prueba.Texto) ? null : prueba.Texto.Trim()
            });
        }

        // ---------------------------------------------------------------- entregar

        /// <summary>
        /// Novedad 1366: al entregar, el reenvío sin tramitar de este envío sobra y se anula (envío, usuario, motivo). Null: no se mira
        /// (los tests); el controlador pone <see cref="ReenvioEntregadoPorLaAgencia.ResolverConContextoPropioAsync(EnviosAgencia, string, string)"/>.
        /// </summary>
        public Func<EnviosAgencia, string, string, Task<ResultadoReenvioEntregado>> ResolverReenvioSobrante { get; set; }

        public async Task<ResultadoReparto<EstadoEnvioRepartoDTO>> Entregar(int envioId, EntregaRepartoDTO peticion, string usuario,
            OrigenPeticionReparto origen = null)
        {
            // Sugerencia 1277: la parada de un envío interno tiene su propio camino (sin cobro, firma ni DNI), con las mismas reglas.
            if (ReglasEnviosInternos.EsParadaEnvioInterno(envioId))
            {
                return await EntregarEnvioInterno(envioId, peticion, usuario, origen).ConfigureAwait(false);
            }
            // NestoAPI#772: los bultos leídos tienen que ser de la parada (y, con el interruptor, hay que leerlos).
            ResultadoReparto<EstadoEnvioRepartoDTO> bultosMal = await ValidarBultosEntrega(envioId, peticion).ConfigureAwait(false);
            if (bultosMal != null)
            {
                return bultosMal;
            }
            // Punto 6 (20/11/26): con Reparto.CargaObligatoria, lo que no ha cargado quien entrega no se entrega sin leer algo suyo.
            ResultadoReparto<EstadoEnvioRepartoDTO> noCargada = await ComprobarCargaObligatoria(envioId, peticion, usuario).ConfigureAwait(false);
            if (noCargada != null)
            {
                return noCargada;
            }
            ResultadoReparto<EstadoEnvioRepartoDTO> resultado = NucleoParadasReparto.EsReposicion(envioId)
                ? await EntregarReposicion(NucleoParadasReparto.IdReposicion(envioId), peticion, usuario).ConfigureAwait(false)
                : await EntregarEnvio(envioId, peticion, usuario).ConfigureAwait(false);
            if (resultado.Tipo == TipoResultadoReparto.Ok)
            {
                // NestoAPI#772: salen de la furgoneta (los leídos o los de la parada que llevaba). Nunca rompe la entrega.
                await AnotarEntrega(envioId, peticion, usuario, resultado.Contenido).ConfigureAwait(false);
                // NestoAPI#880: qué bultos faltan (y, si es la primera vez, el aviso). Nunca rompe la entrega.
                await CompletarEntregaIncompleta(envioId, peticion, usuario, resultado.Contenido).ConfigureAwait(false);
                // NestoAPI#881 (corte 3): el tiempo real de la parada (idempotente por la clave). Nunca rompe la entrega.
                await ApuntarTiempoParada(envioId, new DatosTiempoParada
                {
                    Clave = peticion.ClaveIdempotencia,
                    Resultado = TiempoParadaReparto.RESULTADO_ENTREGADA,
                    Fin = peticion.FechaHora ?? ahora(),
                    Ir = peticion.FechaHoraIr,
                    Llegada = peticion.FechaHoraLlegada,
                    Latitud = peticion.Latitud,
                    Longitud = peticion.Longitud,
                    FormaCobro = peticion.CobroReembolso,
                    ImporteCobrado = peticion.ImporteCobrado,
                    BultosRecogidos = peticion.BultosRecogidos
                }, usuario).ConfigureAwait(false);
                // Novedad 1366: entregado el original, su reenvío sin tramitar sobra (la misma anulación que el seguimiento). Nunca rompe.
                if (resultado.Contenido?.EsNueva == true && resultado.Contenido.EnvioEntregado != null && ResolverReenvioSobrante != null)
                {
                    try
                    {
                        _ = await ResolverReenvioSobrante(resultado.Contenido.EnvioEntregado, usuario,
                            ReenvioEntregadoPorLaAgencia.MotivoPorEstado(resultado.Contenido.EnvioEntregado.Estado)).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        ElmahHelper.Log(new Exception($"[Reparto propio] El envío {envioId} está entregado, pero no se pudo anular su reenvío: {ex.Message}", ex));
                    }
                }
            }
            Avisar(resultado.Tipo, usuario, RepartoCambiadoDTO.MOTIVO_ENTREGA, origen);
            return resultado;
        }

        /// <param name="historiaExtra">
        /// 02/12/26: una línea más en EnviosHistoria (Campo «Nota»), en la MISMA transacción, para los cierres que no hace el repartidor en la
        /// parada (dar por entregado desde la oficina, recogida cerrada al descargar sus bultos). Null en la entrega de siempre.
        /// </param>
        private async Task<ResultadoReparto<EstadoEnvioRepartoDTO>> EntregarEnvio(int envioId, EntregaRepartoDTO peticion, string usuario,
            string historiaExtra = null)
        {
            if (!repositorio.ScriptAplicado())
            {
                return Invalido(MENSAJE_FALTA_SCRIPT);
            }
            if (peticion == null || peticion.ClaveIdempotencia == Guid.Empty)
            {
                return Invalido("Falta la ClaveIdempotencia de la entrega.");
            }
            if (peticion.BultosRecogidos.HasValue && (peticion.BultosRecogidos.Value < 0 || peticion.BultosRecogidos.Value > NestoAPI.Models.PedidosVenta.TiposNotaEntrega.BULTOS_MAXIMO))
            {
                return Invalido($"Los bultos recogidos tienen que estar entre 0 y {NestoAPI.Models.PedidosVenta.TiposNotaEntrega.BULTOS_MAXIMO}.");
            }
            string receptor = Limpio(peticion.Receptor);
            string dni = Limpio(peticion.DniReceptor);
            string observaciones = Limpio(peticion.Observaciones);
            if (receptor != null && receptor.Length > MAXIMO_RECEPTOR)
            {
                return Invalido($"El nombre de quien recoge no puede pasar de {MAXIMO_RECEPTOR} caracteres.");
            }
            if (dni != null && dni.Length > MAXIMO_DNI)
            {
                return Invalido($"El documento de quien recoge no puede pasar de {MAXIMO_DNI} caracteres.");
            }
            if (observaciones != null && observaciones.Length > MAXIMO_TEXTO)
            {
                return Invalido($"Las observaciones no pueden pasar de {MAXIMO_TEXTO} caracteres.");
            }
            // Punto 5 (20/11/26): el comentario de una recogida
            string comentario = Limpio(peticion.Comentario);
            string comentarioMal = ReglasParadaRecogida.ValidarTexto(comentario, false, "El comentario");
            if (comentarioMal != null)
            {
                return Invalido(comentarioMal);
            }
            string cobro = null;
            if (!string.IsNullOrWhiteSpace(peticion.CobroReembolso))
            {
                if (string.Equals(peticion.CobroReembolso.Trim(), PruebaEntregaReparto.COBRO_TARJETA, StringComparison.OrdinalIgnoreCase))
                {
                    // NestoAPI#773: «Tarjeta» = el enlace con tarjeta del reparto, ya pagado (lo comprueba CobroEntrega). Sin él, como antes.
                    if (CobroEntrega?.AdmiteTarjeta() != true)
                    {
                        return Invalido(MENSAJE_SIN_DATAFONO);
                    }
                    cobro = PruebaEntregaReparto.COBRO_TARJETA;
                }
                else
                {
                    cobro = Cobros.FirstOrDefault(c => string.Equals(c, peticion.CobroReembolso.Trim(), StringComparison.OrdinalIgnoreCase));
                }
                if (cobro == null)
                {
                    return Invalido("El cobro del reembolso tiene que ser Efectivo, Tarjeta (enlace pagado), Enlace o NoCobrado.");
                }
            }
            if (peticion.ImporteCobrado.HasValue && peticion.ImporteCobrado.Value < 0)
            {
                return Invalido("El importe cobrado no puede ser negativo.");
            }
            string correoEnlace = null;
            if (cobro == PruebaEntregaReparto.COBRO_ENLACE)
            {
                correoEnlace = Limpio(peticion.CorreoEnlace);
                if (correoEnlace == null)
                {
                    return Invalido("Para cobrar por enlace indique el correo al que se manda el enlace de pago.");
                }
                if (!CorreoFacturacionTienda.EsCorreoValido(correoEnlace))
                {
                    return Invalido($"El correo «{correoEnlace}» no es válido: revíselo para mandar el enlace de pago.");
                }
            }
            byte[] firma = null;
            if (!string.IsNullOrWhiteSpace(peticion.FirmaPng))
            {
                firma = LeerPng(peticion.FirmaPng, out string error);
                if (firma == null)
                {
                    return Invalido(error);
                }
            }

            EnviosAgencia envio = await repositorio.LeerEnvio(envioId).ConfigureAwait(false);
            if (envio == null || envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                return NoEncontrado(envioId);
            }

            ResultadoReparto<EstadoEnvioRepartoDTO> repetida = await YaRegistrada(peticion.ClaveIdempotencia, envioId, PruebaEntregaReparto.TIPO_ENTREGA).ConfigureAwait(false);
            if (repetida != null)
            {
                return repetida;
            }
            if (envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO)
            {
                return Conflicto($"El envío {envio.Numero} ya está entregado.");
            }
            if (envio.Estado != Constantes.Agencias.ESTADO_TRAMITADO && envio.Estado != Constantes.Agencias.ESTADO_INCIDENTADO)
            {
                return Conflicto(NoEstaEnReparto(envio));
            }

            // El cobro: con reembolso y sin decir nada, «no cobrado» (Carlos 29/10/26: de momento es opcional).
            decimal reembolso = envio.Reembolso > 0 ? envio.Reembolso : 0m;
            if (cobro == null && reembolso > 0)
            {
                cobro = PruebaEntregaReparto.COBRO_NO_COBRADO;
            }
            // NestoAPI#773: «Tarjeta» solo con el enlace del envío pagado; sin cobrar, con autorización; ni efectivo con el enlace pagado.
            ComprobacionCobroEntrega comprobacion = null;
            // NestoAPI#759: en las notas de recogida, los bultos que se trae. NestoAPI#786: una nota de cobro liquida sus efectos.
            NotaParadaReparto nota = await NotaDe(envio.Pedido).ConfigureAwait(false);
            // Carlos 26/11/26: cobrar en efectivo MÁS que el reembolso pide confirmación (ConfirmarCobroDeMas). El reintento con la misma clave
            // ya ha salido arriba (YaRegistrada), así que no se frena. Las notas de cobro no cambian.
            if (ReglaReembolsoEntero.PideConfirmarDeMas(cobro == PruebaEntregaReparto.COBRO_EFECTIVO, nota?.EsCobro == true, reembolso,
                peticion.ImporteCobrado, peticion.ConfirmarCobroDeMas))
            {
                return new ResultadoReparto<EstadoEnvioRepartoDTO>
                {
                    Tipo = TipoResultadoReparto.Conflicto,
                    Mensaje = ReglaReembolsoEntero.MensajeDeMas(reembolso, peticion.ImporteCobrado.Value),
                    Codigo = ReglaReembolsoEntero.CODIGO_DE_MAS,
                    Detalles = new { reembolso, importeCobrado = peticion.ImporteCobrado.Value, deMas = peticion.ImporteCobrado.Value - reembolso }
                };
            }
            if (CobroEntrega != null)
            {
                // 19/11/26: el reembolso entero o autorizado no se aplica a las notas de cobro (lo que se cobre de menos queda a cuenta)
                comprobacion = await CobroEntrega.Comprobar(envio, cobro, peticion, usuario, nota?.EsCobro == true).ConfigureAwait(false);
                if (comprobacion.Error != null)
                {
                    return comprobacion.Codigo == null
                        ? Invalido(comprobacion.Error)
                        : new ResultadoReparto<EstadoEnvioRepartoDTO> { Tipo = TipoResultadoReparto.Conflicto, Mensaje = comprobacion.Error, Codigo = comprobacion.Codigo };
                }
            }
            bool recogida = nota?.EsRecogida == true;
            bool notaCobro = nota?.EsCobro == true;
            string comentarioRecogida = recogida ? comentario : null;
            bool efectivo = cobro == PruebaEntregaReparto.COBRO_EFECTIVO;
            bool enlace = cobro == PruebaEntregaReparto.COBRO_ENLACE;
            // Con enlace, ImporteCobrado es el importe del enlace (aún no cobrado: entra por la notificación de Redsys).
            // Con tarjeta, lo pagado con el enlace (ya contabilizado por ServicioPagos: aquí no se contabiliza nada).
            decimal? importeCobrado = cobro == null ? peticion.ImporteCobrado
                : efectivo || enlace ? peticion.ImporteCobrado ?? reembolso
                : cobro == PruebaEntregaReparto.COBRO_TARJETA ? comprobacion?.ImporteCobrado ?? reembolso
                : 0m;
            decimal? aContabilizar = null;
            string cuentaCaja = null;
            bool cobrarEfectosNota = false;
            if (efectivo && importeCobrado > 0 && MomentosContabilizarReembolso.De(envio.Agencia) == MomentoContabilizarReembolso.AlEntregar)
            {
                // Carlos 29/10/26: la caja es del REPARTIDOR, no de la agencia (con dos repartidores, cada uno cobra en su caja).
                cuentaCaja = CajaDelUsuario(usuario);
                if (cuentaCaja == null)
                {
                    return Invalido(MENSAJE_SIN_CAJA);
                }
                // NestoAPI#786: la nota de cobro se cobra como «Cobrar una deuda» (#766): sus efectos en su orden y lo que sobre, a cuenta.
                if (notaCobro && CobrosDeuda != null)
                {
                    cobrarEfectosNota = true;
                }
                else
                {
                    aContabilizar = importeCobrado;
                }
            }
            RespuestaIniciarPago pago = null;
            if (enlace)
            {
                if (!(importeCobrado > 0))
                {
                    return Invalido("No hay importe para el enlace de pago: indique el importe a cobrar.");
                }
                // NestoAPI#807: la empresa de la factura pendiente del pedido según el extracto (EnviosAgencia.Empresa es siempre la 1);
                // si es la 3, no hay enlace: se cobra siempre en efectivo.
                CobroEnvioReparto destino = await CobroDelEnvio(envio).ConfigureAwait(false);
                if (!ServicioCobroTarjetaReparto.AdmiteTarjeta(destino.Empresa))
                {
                    return Invalido(string.Format(ServicioCobroTarjetaReparto.MENSAJE_EMPRESA_EFECTIVO, destino.Empresa));
                }
                // El mismo enlace que manda Nesto desde el pedido («Pago pedido N de Nueva Visión»): el concepto lleva el pedido
                // (#679, EnlacesPagoPedido). Antes de tocar nada: si falla, el envío sigue como estaba. Un reintento con la misma
                // clave ya registrada no llega aquí (YaRegistrada devuelve el enlace guardado).
                try
                {
                    pago = await pagos().IniciarPago(new SolicitudPagoTPV
                    {
                        Empresa = destino.Empresa,
                        Cliente = envio.Cliente?.Trim(),
                        Contacto = envio.Contacto?.Trim(),
                        Importe = importeCobrado.Value,
                        Descripcion = ConceptoEnlace(envio),
                        Correo = correoEnlace,
                        Vendedor = envio.Vendedor?.Trim()
                    }, usuario).ConfigureAwait(false);
                }
                catch (ArgumentException ex)
                {
                    return Invalido($"No se ha podido crear el enlace de pago del envío {envio.Numero}: {ex.Message}");
                }
            }

            // Antes de tocar el envío (lo cambia AplicarSeguimiento y el cobro guarda en el mismo contexto): si el cobro falla, nada cambia.
            int? asientoNota = null;
            if (cobrarEfectosNota)
            {
                // NestoAPI#786: el efectivo de la nota de cobro, por la puerta de «Cobrar una deuda» (#766) con la MISMA clave que la
                // entrega: idempotente, así que un reintento (también si falla lo de abajo) no contabiliza dos veces.
                ResultadoReparto<ResultadoCobroDeudaDTO> cobrado = await CobrosDeuda.Cobrar(new CobroDeudaRepartoDTO
                {
                    Cliente = envio.Cliente?.Trim(),
                    Contacto = envio.Contacto?.Trim(),
                    Efectos = (nota.EfectosCobro ?? new List<EfectoCobroReparto>()).Select(e => e.Id).ToList(),
                    Importe = importeCobrado.Value,
                    ClaveIdempotencia = peticion.ClaveIdempotencia,
                    FechaHora = peticion.FechaHora ?? ahora()
                }, usuario).ConfigureAwait(false);
                if (cobrado.Tipo != TipoResultadoReparto.Ok || cobrado.Contenido == null)
                {
                    return Invalido($"No se ha registrado el cobro de la nota de cobro {envio.Pedido}: {cobrado.Mensaje}");
                }
                asientoNota = cobrado.Contenido.Asiento > 0 ? cobrado.Contenido.Asiento : (int?)null;
                cuentaCaja = cobrado.Contenido.Caja ?? cuentaCaja;
            }

            // NestoAPI#759: en las notas de recogida, los bultos que se trae (en las demás paradas se ignoran).
            short? bultosRecogidos = recogida && peticion.BultosRecogidos.HasValue ? (short?)peticion.BultosRecogidos.Value : null;

            DateTime fechaHora = peticion.FechaHora ?? ahora();
            var prueba = new PruebaEntregaReparto
            {
                BultosRecogidos = bultosRecogidos,
                EnvioId = envio.Numero,
                ClaveIdempotencia = peticion.ClaveIdempotencia,
                Tipo = PruebaEntregaReparto.TIPO_ENTREGA,
                FechaHora = fechaHora,
                Receptor = receptor,
                DniReceptor = dni,
                CobroReembolso = cobro,
                ImporteCobrado = importeCobrado,
                CuentaCaja = cuentaCaja,
                Asiento = asientoNota,
                PagoTPVId = pago?.IdPago ?? comprobacion?.PagoTPVId,
                UrlPago = pago?.UrlPaginaPago ?? comprobacion?.UrlPago,
                Texto = ReglasParadaRecogida.TextoPrueba(observaciones, comentarioRecogida),
                Latitud = peticion.Latitud,
                Longitud = peticion.Longitud,
                Usuario = usuario,
                FechaRegistro = ahora(),
                TieneFirma = firma != null
            };
            // NestoAPI#880: qué bultos faltan. El envío queda Entregado igual, pero «incompleto» (DetalleEstado + historia, en la misma transacción).
            EvaluacionBultosEntrega evaluacion = recogida || notaCobro ? null : await EvaluarBultosEntrega(envio, peticion, usuario).ConfigureAwait(false);
            bool incompleta = evaluacion?.Incompleta == true;
            string observacionesHistoria = recogida
                ? "Reparto propio: recogido" + (bultosRecogidos.HasValue ? $" ({bultosRecogidos.Value} {(bultosRecogidos.Value == 1 ? "bulto" : "bultos")})" : string.Empty)
                    + (comentarioRecogida == null ? string.Empty : $". Comentario: {comentarioRecogida}")
                : notaCobro
                ? "Reparto propio: nota de cobro" + (cobro == null ? string.Empty : $" ({TextoCobro(cobro, importeCobrado)})")
                : "Reparto propio: entregado" + (cobro == null ? string.Empty : $" (reembolso: {TextoCobro(cobro, importeCobrado)})");
            List<EnvioHistoria> historia = Historia(envio, observacionesHistoria, usuario);
            if (historiaExtra != null)
            {
                historia.Add(new EnvioHistoria
                {
                    NumeroEnvio = envio.Numero, Campo = "Nota", ValorAnterior = string.Empty,
                    Observaciones = historiaExtra, Usuario = usuario, FechaModificacion = ahora()
                });
            }
            if (incompleta)
            {
                historia.Add(EntregaIncompletaReparto.Historia(envio, evaluacion, usuario, ahora()));
            }
            SeguimientoEnviosJobsService.AplicarSeguimiento(envio, new SeguimientoEnvioRemoto
            {
                Estado = EstadoEnvioSeguimiento.Entregado,
                FechaEntrega = fechaHora,
                Detalle = incompleta ? EntregaIncompletaReparto.Detalle(evaluacion)
                    : comentarioRecogida != null ? ReglasParadaRecogida.Detalle(ReglasParadaRecogida.PREFIJO_RECOGIDO, comentarioRecogida)
                    : DETALLE_ENTREGADO
            });
            envio.Usuario = usuario;

            // NestoAPI#770: la firma se guarda SELLADA (texto de conformidad, quién, cuándo y dónde); si no se puede sellar, limpia.
            bool sellada = false;
            if (firma != null)
            {
                string conformidad = TextoConformidad(peticion, envio, recogida, bultosRecogidos, cobro, importeCobrado, notaCobro);
                byte[] conSello = await SellarFirma(firma, prueba, conformidad).ConfigureAwait(false);
                if (conSello != null)
                {
                    firma = conSello;
                    sellada = true;
                }
            }

            ResultadoReparto<EstadoEnvioRepartoDTO> resultado = await Registrar(prueba, firma, envio, historia, aContabilizar, usuario, EnvioRepartoDTO.ESTADO_ENTREGADO).ConfigureAwait(false);
            if (resultado.Tipo == TipoResultadoReparto.Ok && resultado.Contenido != null && resultado.Contenido.EsNueva)
            {
                resultado.Contenido.Evaluacion = evaluacion;
                resultado.Contenido.EnvioEntregado = envio;
            }
            if (firma != null && sellada && resultado.Tipo == TipoResultadoReparto.Ok)
            {
                await GuardarFirmaEnBlob(prueba, envio, firma).ConfigureAwait(false);
            }
            if (resultado.Tipo == TipoResultadoReparto.Ok && comprobacion != null)
            {
                await CobroEntrega.Confirmar(comprobacion, envio, usuario).ConfigureAwait(false); // NestoAPI#773: la autorización por teléfono
            }
            // NestoAPI#914: cobro de más confirmado (el repartidor confirma tras el 409 COBRO_DE_MAS) y la entrega registrada. Nunca lanza.
            if (resultado.Tipo == TipoResultadoReparto.Ok && resultado.Contenido?.EsNueva == true && efectivo && !notaCobro
                && peticion.ConfirmarCobroDeMas == true && ReglaReembolsoEntero.EsDeMas(reembolso, peticion.ImporteCobrado))
            {
                ApuntarCobroDeMas(envio, usuario, reembolso, peticion.ImporteCobrado.Value);
            }
            if (resultado.Tipo == TipoResultadoReparto.Ok && resultado.Contenido?.EsNueva == true && comentarioRecogida != null)
            {
                await AvisarSolicitudRecogida(envio.Pedido, true, comentarioRecogida, usuario).ConfigureAwait(false); // Punto 5: nunca lanza
            }
            return resultado;
        }

        /// <summary>NestoAPI#914: la señal de calidad del cobro de más confirmado. Importe = lo cobrado de más. Nunca lanza.</summary>
        internal static void ApuntarCobroDeMas(EnviosAgencia envio, string usuario, decimal reembolso, decimal cobrado)
        {
            try
            {
                Calidad.RegistroCalidad.Apuntar(Calidad.TiposEventoCalidad.COBRO_DE_MAS_CONFIRMADO, usuario, envio.Empresa, envio.Pedido, envio.Cliente,
                    envio.Contacto, $"Envio {envio.Numero}", detalle: new { Reembolso = reembolso, Cobrado = cobrado }, importe: cobrado - reembolso);
            }
            catch (Exception)
            {
                // La señal de calidad nunca cambia la entrega
            }
        }

        // ---------------------------------------------------------------- incidencia

        public async Task<ResultadoReparto<EstadoEnvioRepartoDTO>> Incidencia(int envioId, IncidenciaRepartoDTO peticion, string usuario,
            OrigenPeticionReparto origen = null)
        {
            ResultadoReparto<EstadoEnvioRepartoDTO> resultado = await IncidenciaEnvio(envioId, peticion, usuario).ConfigureAwait(false);
            if (resultado.Tipo == TipoResultadoReparto.Ok)
            {
                // Incidencia 1190: el envío que salió sin cargar queda en su furgoneta (para poder descargarlo). Nunca rompe.
                await AnotarSalidaSinCargar(envioId, peticion, usuario).ConfigureAwait(false);
                // NestoAPI#881 (corte 3): también la visita con incidencia («ausente») tiene su tiempo. Nunca rompe.
                await ApuntarTiempoParada(envioId, new DatosTiempoParada
                {
                    Clave = peticion.ClaveIdempotencia,
                    Resultado = TiempoParadaReparto.RESULTADO_INCIDENCIA,
                    Fin = peticion.FechaHora ?? ahora(),
                    Ir = peticion.FechaHoraIr,
                    Llegada = peticion.FechaHoraLlegada,
                    Latitud = peticion.Latitud,
                    Longitud = peticion.Longitud
                }, usuario).ConfigureAwait(false);
            }
            Avisar(resultado.Tipo, usuario, RepartoCambiadoDTO.MOTIVO_INCIDENCIA, origen);
            return resultado;
        }

        private async Task<ResultadoReparto<EstadoEnvioRepartoDTO>> IncidenciaEnvio(int envioId, IncidenciaRepartoDTO peticion, string usuario)
        {
            if (ReglasEnviosInternos.EsParadaEnvioInterno(envioId))
            {
                return Invalido("Un envío interno no lleva incidencias: si no puede dejarlo, vuelva con él al almacén y descárguelo.");
            }
            if (NucleoParadasReparto.EsReposicion(envioId))
            {
                return Invalido("Una parada de reposición no lleva incidencias: si no puede dejarla en la tienda, vuelva con ella al almacén y avise a la tienda.");
            }
            if (!repositorio.ScriptAplicado())
            {
                return Invalido(MENSAJE_FALTA_SCRIPT);
            }
            if (peticion == null || peticion.ClaveIdempotencia == Guid.Empty)
            {
                return Invalido("Falta la ClaveIdempotencia de la incidencia.");
            }
            string motivo = Motivos.Keys.FirstOrDefault(m => string.Equals(m, peticion.Motivo?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (motivo == null)
            {
                return Invalido("El motivo de la incidencia tiene que ser Ausente, DireccionIncorrecta, Rechazado, FaltanBultos, NadaQueRecoger, ReembolsoNoCobrado u Otro.");
            }
            string texto = Limpio(peticion.Texto);
            if (motivo == IncidenciaRepartoDTO.OTRO && texto == null)
            {
                return Invalido("Con el motivo «Otro» hay que escribir qué ha pasado.");
            }
            if (texto != null && texto.Length > MAXIMO_TEXTO)
            {
                return Invalido($"El texto de la incidencia no puede pasar de {MAXIMO_TEXTO} caracteres.");
            }

            EnviosAgencia envio = await repositorio.LeerEnvio(envioId).ConfigureAwait(false);
            if (envio == null || envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                return NoEncontrado(envioId);
            }
            ResultadoReparto<EstadoEnvioRepartoDTO> repetida = await YaRegistrada(peticion.ClaveIdempotencia, envioId, PruebaEntregaReparto.TIPO_INCIDENCIA).ConfigureAwait(false);
            if (repetida != null)
            {
                return repetida;
            }
            if (envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO)
            {
                return Conflicto($"El envío {envio.Numero} ya está entregado: no se puede poner una incidencia.");
            }
            if (envio.Estado != Constantes.Agencias.ESTADO_TRAMITADO && envio.Estado != Constantes.Agencias.ESTADO_INCIDENTADO)
            {
                return Conflicto(NoEstaEnReparto(envio));
            }
            if (motivo == IncidenciaRepartoDTO.NADA_QUE_RECOGER && (await NotaDe(envio.Pedido).ConfigureAwait(false))?.EsRecogida != true)
            {
                return Invalido("«No había nada que recoger» solo vale para las notas de recogida.");
            }
            if (motivo == IncidenciaRepartoDTO.REEMBOLSO_NO_COBRADO)
            {
                // NestoAPI#773: la CHECK de Motivo la amplía el script de #773 (sin él, el INSERT fallaría: lección de #698)
                if (CobroEntrega?.ScriptAplicado() != true)
                {
                    return Invalido(ServicioCobroTarjetaReparto.MENSAJE_FALTA_SCRIPT);
                }
                if (!(envio.Reembolso > 0))
                {
                    return Invalido("«Reembolso no cobrado» solo vale para los envíos con reembolso.");
                }
            }

            DateTime fechaHora = peticion.FechaHora ?? ahora();
            var prueba = new PruebaEntregaReparto
            {
                EnvioId = envio.Numero,
                ClaveIdempotencia = peticion.ClaveIdempotencia,
                Tipo = PruebaEntregaReparto.TIPO_INCIDENCIA,
                FechaHora = fechaHora,
                Motivo = motivo,
                Texto = texto,
                Latitud = peticion.Latitud,
                Longitud = peticion.Longitud,
                Usuario = usuario,
                FechaRegistro = ahora()
            };
            string detalle = DetalleIncidencia(motivo, texto);
            short estadoAnterior = envio.Estado;
            List<EnvioHistoria> historia = Historia(envio, "Reparto propio: incidencia (" + Motivos[motivo] + ")", usuario);
            SeguimientoEnviosJobsService.AplicarSeguimiento(envio, new SeguimientoEnvioRemoto
            {
                Estado = EstadoEnvioSeguimiento.Incidentado,
                Detalle = detalle
            });
            envio.Usuario = usuario;

            ResultadoReparto<EstadoEnvioRepartoDTO> resultado = await Registrar(prueba, null, envio, historia, null, usuario, EnvioRepartoDTO.ESTADO_INCIDENTADO).ConfigureAwait(false);
            if (resultado.Tipo == TipoResultadoReparto.Ok && AvisadorIncidenciasEnvio.PasaAIncidencia(estadoAnterior, envio) && avisarIncidencia != null)
            {
                // #666: como cuando la incidencia la da una agencia. Nunca rompe la respuesta.
                try
                {
                    await avisarIncidencia(envio).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Reparto propio #739] No se pudo avisar de la incidencia del envío {envio.Numero}: {ex.Message}", ex));
                }
            }
            return resultado;
        }

        // ---------------------------------------------------------------- mis cobros

        /// <summary>
        /// GET api/RepartoPropio/MisCobros: el extracto contable del día de la caja del usuario (su CajaDefecto), el mismo que el
        /// de la ventana de Cajas de Nesto (api/Informes/ExtractoContable). Importe = Debe − Haber de la caja (positivo, entra).
        /// NestoAPI#802: por empresa (siempre la 1; la 3 si tiene apuntes ese día o saldo) y los campos de arriba, los totales.
        /// </summary>
        public async Task<ResultadoReparto<MisCobrosRepartoDTO>> MisCobros(DateTime? fecha, string usuario)
        {
            string cuenta = CajaDelUsuario(usuario);
            if (cuenta == null)
            {
                return ResultadoReparto<MisCobrosRepartoDTO>.Mal(TipoResultadoReparto.Invalido, MENSAJE_SIN_CAJA);
            }
            DateTime dia = (fecha ?? ahora()).Date;
            MisCobrosRepartoDTO cobros = await CajaReparto.Leer(informes(), cuenta, dia).ConfigureAwait(false);
            return ResultadoReparto<MisCobrosRepartoDTO>.Bien(cobros);
        }

        // ---------------------------------------------------------------- piezas

        /// <summary>
        /// La CajaDefecto del usuario (empresa 1, sin dominio), SOLO de su propia fila: la de «(defecto)» sería la caja de otro.
        /// Null si no la tiene.
        /// </summary>
        private string CajaDelUsuario(string usuario)
        {
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return null;
            }
            return CajaReparto.CajaDelUsuario(parametros, usuario);
        }

        private async Task<ResultadoReparto<EstadoEnvioRepartoDTO>> Registrar(PruebaEntregaReparto prueba, byte[] firma, EnviosAgencia envio,
            List<EnvioHistoria> historia, decimal? aContabilizar, string usuario, string estado)
        {
            try
            {
                int asiento = await repositorio.Registrar(prueba, firma, envio, historia, aContabilizar, usuario).ConfigureAwait(false);
                // NestoAPI#786: el asiento del cobro de una nota de cobro ya viene puesto (lo contabiliza «Cobrar una deuda»)
                prueba.Asiento = asiento > 0 ? asiento : prueba.Asiento;
            }
            catch (ClaveIdempotenciaRepetidaException)
            {
                // Dos peticiones a la vez con la misma clave: la otra ganó. Misma clave = misma respuesta.
                ResultadoReparto<EstadoEnvioRepartoDTO> repetida = await YaRegistrada(prueba.ClaveIdempotencia, prueba.EnvioId, prueba.Tipo).ConfigureAwait(false);
                return repetida ?? Conflicto("Esa entrega ya se está registrando. Vuelva a intentarlo.");
            }
            catch (NestoBusinessException ex)
            {
                // La contabilización del reembolso (sin cuenta, sin diario...): nada se ha guardado.
                return Invalido($"No se ha registrado {(prueba.Tipo == PruebaEntregaReparto.TIPO_ENTREGA ? "la entrega" : "la incidencia")} del envío {envio.Numero}: {ex.Message}");
            }
            return ResultadoReparto<EstadoEnvioRepartoDTO>.Bien(new EstadoEnvioRepartoDTO { EnvioId = envio.Numero, Estado = estado, UrlPago = prueba.UrlPago, EsNueva = true });
        }

        /// <summary>Misma clave = misma respuesta; la clave de otro envío o de otra operación, 409. Null si la clave es nueva.</summary>
        private async Task<ResultadoReparto<EstadoEnvioRepartoDTO>> YaRegistrada(Guid clave, int envioId, string tipo)
        {
            PruebaEntregaReparto previa = await repositorio.LeerPorClave(clave).ConfigureAwait(false);
            if (previa == null)
            {
                return null;
            }
            if (previa.EnvioId != envioId || !string.Equals(previa.Tipo, tipo, StringComparison.OrdinalIgnoreCase))
            {
                return Conflicto($"Esa ClaveIdempotencia ya se usó para {(previa.Tipo == PruebaEntregaReparto.TIPO_ENTREGA ? "la entrega" : "una incidencia")} " +
                    $"del envío {previa.EnvioId}. Cada entrega o incidencia lleva su propia clave.");
            }
            return ResultadoReparto<EstadoEnvioRepartoDTO>.Bien(new EstadoEnvioRepartoDTO
            {
                EnvioId = envioId,
                Estado = tipo == PruebaEntregaReparto.TIPO_ENTREGA ? EnvioRepartoDTO.ESTADO_ENTREGADO : EnvioRepartoDTO.ESTADO_INCIDENTADO,
                // El enlace que ya se mandó: un reintento no crea otro.
                UrlPago = previa.UrlPago
            });
        }

        /// <summary>NestoAPI#807: la empresa del cobro del envío (y la factura que liquida) según el extracto del cliente.</summary>
        private async Task<CobroEnvioReparto> CobroDelEnvio(EnviosAgencia envio)
        {
            Dictionary<int, CobroEnvioReparto> cobros = await repositorio.LeerCobrosDeEnvios(new[] { envio }).ConfigureAwait(false);
            return cobros != null && cobros.TryGetValue(envio.Numero, out CobroEnvioReparto cobro) && !string.IsNullOrWhiteSpace(cobro?.Empresa)
                ? cobro
                : new CobroEnvioReparto { Empresa = EmpresaDelCobroReparto.SinExtracto(null, envio.Empresa) };
        }

        /// <summary>
        /// NestoAPI#807: la empresa del cobro de las paradas con reembolso (de ella sale <c>AdmiteTarjeta</c>: la PDA no ofrece tarjeta
        /// si la factura pendiente es de la 3), con una sola lectura para toda la lista. Si falla, la lista sale igual (sin ella) y
        /// el enlace se sigue rechazando al pedirlo.
        /// </summary>
        private async Task CompletarEmpresaCobro(List<EnvioRepartoDTO> lista, IEnumerable<EnviosAgencia> envios)
        {
            var enLista = new HashSet<int>(lista.Select(p => p.EnvioId));
            List<EnviosAgencia> conReembolso = (envios ?? Enumerable.Empty<EnviosAgencia>())
                .Where(e => e != null && e.Reembolso > 0 && enLista.Contains(e.Numero))
                .ToList();
            if (conReembolso.Count == 0)
            {
                return;
            }
            Dictionary<int, CobroEnvioReparto> cobros;
            try
            {
                cobros = await repositorio.LeerCobrosDeEnvios(conReembolso).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Reparto propio #807] No se ha podido leer la empresa del cobro de {conReembolso.Count} paradas: " +
                    ex.Message, ex));
                return;
            }
            foreach (EnvioRepartoDTO parada in lista)
            {
                if (cobros != null && cobros.TryGetValue(parada.EnvioId, out CobroEnvioReparto cobro) && !string.IsNullOrWhiteSpace(cobro?.Empresa))
                {
                    parada.EmpresaCobro = cobro.Empresa;
                }
            }
        }

        /// <summary>«Pago pedido 928000 de Nueva Visión», como el enlace que manda Nesto desde el pedido. Sin pedido, el envío.</summary>
        internal static string ConceptoEnlace(EnviosAgencia envio)
            => envio.Pedido.HasValue
                ? $"Pago pedido {envio.Pedido.Value} de Nueva Visión"
                : $"Pago envío {envio.Numero} de Nueva Visión";

        // Estado y detalle ANTERIORES (como CierreManualEnvio). Nunca la firma ni el DNI.
        private List<EnvioHistoria> Historia(EnviosAgencia envio, string observaciones, string usuario)
        {
            DateTime momento = ahora();
            return new List<EnvioHistoria>
            {
                new EnvioHistoria { NumeroEnvio = envio.Numero, Campo = "Estado", ValorAnterior = envio.Estado.ToString(), Observaciones = observaciones, Usuario = usuario, FechaModificacion = momento },
                new EnvioHistoria { NumeroEnvio = envio.Numero, Campo = "DetalleEstado", ValorAnterior = Recortar(envio.DetalleEstado?.Trim() ?? string.Empty, NVEntities.LONGITUD_HISTORIA_ENVIO), Observaciones = observaciones, Usuario = usuario, FechaModificacion = momento }
            };
        }

        internal static string DetalleIncidencia(string motivo, string texto)
        {
            string detalle = "Reparto propio: " + Motivos[motivo] + (texto == null ? string.Empty : ". " + texto);
            return Recortar(detalle, 100);
        }

        private static string TextoCobro(string cobro, decimal? importe)
            => cobro == PruebaEntregaReparto.COBRO_NO_COBRADO ? "no cobrado"
            : $"{(cobro == PruebaEntregaReparto.COBRO_ENLACE ? "enlace de pago enviado de" : cobro == PruebaEntregaReparto.COBRO_TARJETA ? "pagado con tarjeta (enlace)" : cobro.ToLowerInvariant())} {(importe ?? 0m).ToString("N2", new System.Globalization.CultureInfo("es-ES"))} €";

        internal static string EstadoTexto(short estado)
        {
            switch (estado)
            {
                case Constantes.Agencias.ESTADO_TRAMITADO: return EnvioRepartoDTO.ESTADO_TRAMITADO;
                case Constantes.Agencias.ESTADO_INCIDENTADO: return EnvioRepartoDTO.ESTADO_INCIDENTADO;
                case Constantes.Agencias.ESTADO_ENTREGADO: return EnvioRepartoDTO.ESTADO_ENTREGADO;
                default: return null;
            }
        }

        private static string NoEstaEnReparto(EnviosAgencia envio) => NoEstaEnReparto(envio.Numero, envio.Estado);

        /// <summary>
        /// Sugerencia 1701: el cerrado a mano lo dice claro (sus bultos se dieron por vueltos al almacén: no se cargan ni se reparten).
        /// </summary>
        internal static string NoEstaEnReparto(int numero, short estado)
            => estado < Constantes.Agencias.ESTADO_TRAMITADO
                ? $"El envío {numero} todavía no está tramitado: tramítelo antes de repartirlo."
                : estado == Constantes.Agencias.ESTADO_CERRADO_A_MANO
                    ? $"El envío {numero} ya no está en reparto: se dio por cerrado en la oficina con sus bultos en el almacén. No lo cargue: " +
                      "déjelo en el almacén y, si hay que volver a mandarlo, que la oficina haga un envío nuevo."
                    : $"El envío {numero} ya no está en reparto (devuelto o cerrado a mano).";

        private static T ADto<T>(EnviosAgencia e, T dto) where T : EnvioRepartoDTO
        {
            dto.EnvioId = e.Numero;
            dto.Empresa = e.Empresa?.Trim();
            dto.Pedido = e.Pedido;
            dto.Cliente = e.Cliente?.Trim();
            dto.Contacto = e.Contacto?.Trim();
            dto.Nombre = e.Nombre?.Trim();
            dto.Direccion = e.Direccion?.Trim();
            dto.CodigoPostal = e.CodPostal?.Trim();
            dto.Poblacion = e.Poblacion?.Trim();
            dto.Telefono = e.Telefono?.Trim();
            dto.Movil = e.Movil?.Trim();
            string correo = e.Email?.Trim();
            dto.Correo = CorreoFacturacionTienda.EsCorreoValido(correo) ? correo : null;
            dto.Bultos = e.Bultos;
            dto.Reembolso = e.Reembolso > 0 ? e.Reembolso : 0m;
            dto.Estado = EstadoTexto(e.Estado);
            dto.Observaciones = e.Observaciones?.Trim();
            dto.FechaReparto = FechaRepartoPropio.DeEnvio(e); // NestoAPI#831
            return dto;
        }

        /// <summary>El PNG de la firma, o null con el motivo (sin repetir el contenido: es un dato personal).</summary>
        internal static byte[] LeerPng(string base64, out string error)
        {
            error = null;
            string limpio = base64.Trim();
            int coma = limpio.IndexOf(',');
            if (limpio.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && coma > 0)
            {
                limpio = limpio.Substring(coma + 1);
            }
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(limpio);
            }
            catch (FormatException)
            {
                error = "La firma no está en base64.";
                return null;
            }
            if (bytes.Length > MAXIMO_FIRMA_BYTES)
            {
                error = "La firma es demasiado grande (más de 1 MB).";
                return null;
            }
            if (bytes.Length < CabeceraPng.Length || !CabeceraPng.SequenceEqual(bytes.Take(CabeceraPng.Length)))
            {
                error = "La firma tiene que ser una imagen PNG.";
                return null;
            }
            return bytes;
        }

        private static string Limpio(string valor) => string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();

        private static string Recortar(string valor, int maximo) => valor.Length <= maximo ? valor : valor.Substring(0, maximo);

        private static ResultadoReparto<EstadoEnvioRepartoDTO> Invalido(string mensaje)
            => ResultadoReparto<EstadoEnvioRepartoDTO>.Mal(TipoResultadoReparto.Invalido, mensaje);

        private static ResultadoReparto<EstadoEnvioRepartoDTO> Conflicto(string mensaje)
            => ResultadoReparto<EstadoEnvioRepartoDTO>.Mal(TipoResultadoReparto.Conflicto, mensaje);

        private static ResultadoReparto<EstadoEnvioRepartoDTO> NoEncontrado(int envioId)
            => ResultadoReparto<EstadoEnvioRepartoDTO>.Mal(TipoResultadoReparto.NoEncontrado, $"No existe el envío {envioId} del reparto propio.");
    }
}
