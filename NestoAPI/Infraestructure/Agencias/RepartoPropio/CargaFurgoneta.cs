using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Data.SqlClient;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>Una fila de EnviosAgenciaCargaBultos: un bulto que un repartidor ha escaneado al cargar la furgoneta.</summary>
    public class CargaBultoReparto
    {
        public int Id { get; set; }
        public int EnvioId { get; set; }
        public int Bulto { get; set; }
        public string Usuario { get; set; }
        public DateTime FechaHora { get; set; }
        public Guid ClaveIdempotencia { get; set; }
        public DateTime FechaRegistro { get; set; }
    }

    /// <summary>Ariadna#63: la tabla de la carga (Scripts/Issue739_CargaFurgoneta.sql), fuera del EDMX.</summary>
    public interface IRepositorioCargaFurgoneta
    {
        /// <summary>¿Existe EnviosAgenciaCargaBultos?</summary>
        bool ScriptAplicado();
        /// <summary>Las cargas de esos envíos, en el orden en que se registraron (Id).</summary>
        Task<List<CargaBultoReparto>> LeerCargas(IReadOnlyCollection<int> envios);
        Task<CargaBultoReparto> LeerPorClave(Guid clave);
        /// <summary>En UNA transacción: la carga y la historia del envío (si la hay).</summary>
        /// <exception cref="ClaveIdempotenciaRepetidaException">Otra petición ya registró esa clave.</exception>
        Task Registrar(CargaBultoReparto carga, IList<EnvioHistoria> historia);
    }

    public class RepositorioCargaFurgoneta : IRepositorioCargaFurgoneta
    {
        public const string TABLA = "EnviosAgenciaCargaBultos";
        private const string COLUMNAS = "Id, EnvioId, CAST(Bulto AS int) AS Bulto, RTRIM(Usuario) AS Usuario, FechaHora, ClaveIdempotencia, FechaRegistro";

        private readonly NVEntities db;

        public RepositorioCargaFurgoneta(NVEntities db)
        {
            this.db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public bool ScriptAplicado() => ColumnasOpcionales.ExisteTabla(db, TABLA);

        public Task<List<CargaBultoReparto>> LeerCargas(IReadOnlyCollection<int> envios)
        {
            if (envios == null || envios.Count == 0)
            {
                return Task.FromResult(new List<CargaBultoReparto>());
            }
            // Enteros en el texto (sin inyección posible): va por IX_EnviosAgenciaCargaBultos_EnvioId.
            string lista = string.Join(", ", envios.Distinct().Select(e => e.ToString(CultureInfo.InvariantCulture)));
            return db.Database.SqlQuery<CargaBultoReparto>($"SELECT {COLUMNAS} FROM dbo.{TABLA} WHERE EnvioId IN ({lista}) ORDER BY Id").ToListAsync();
        }

        public async Task<CargaBultoReparto> LeerPorClave(Guid clave)
            => (await db.Database.SqlQuery<CargaBultoReparto>($"SELECT TOP 1 {COLUMNAS} FROM dbo.{TABLA} WHERE ClaveIdempotencia = @clave",
                new SqlParameter("@clave", SqlDbType.UniqueIdentifier) { Value = clave }).ToListAsync().ConfigureAwait(false)).FirstOrDefault();

        public async Task Registrar(CargaBultoReparto carga, IList<EnvioHistoria> historia)
        {
            using (DbContextTransaction transaccion = db.Database.BeginTransaction())
            {
                try
                {
                    // Sugerencia 1701: bajo el bloqueo del envío (el mismo que «Dar por cerrado»), su estado otra vez: si se acaba de
                    // cerrar a mano (o se ha entregado, devuelto…), no se carga. Sin bloqueo a tiempo, tampoco: que vuelva a leerlo.
                    if (!await BloqueoEnvioRepartoPropio.Tomar(db, carga.EnvioId).ConfigureAwait(false))
                    {
                        throw new EnvioFueraDeRepartoException(-1);
                    }
                    short? estado = await BloqueoEnvioRepartoPropio.LeerEstado(db, carga.EnvioId).ConfigureAwait(false);
                    if (estado.HasValue && estado != Constantes.Agencias.ESTADO_TRAMITADO && estado != Constantes.Agencias.ESTADO_INCIDENTADO)
                    {
                        throw new EnvioFueraDeRepartoException(estado.Value);
                    }
                    try
                    {
                        _ = await db.Database.ExecuteSqlCommandAsync(
                            $"INSERT INTO dbo.{TABLA} (EnvioId, Bulto, Usuario, FechaHora, ClaveIdempotencia, FechaRegistro) " +
                            "VALUES (@EnvioId, @Bulto, @Usuario, @FechaHora, @Clave, @FechaRegistro)",
                            new SqlParameter("@EnvioId", SqlDbType.Int) { Value = carga.EnvioId },
                            new SqlParameter("@Bulto", SqlDbType.SmallInt) { Value = (short)carga.Bulto },
                            new SqlParameter("@Usuario", SqlDbType.VarChar, 50) { Value = Recortar(carga.Usuario, 50) },
                            new SqlParameter("@FechaHora", SqlDbType.DateTime) { Value = carga.FechaHora },
                            new SqlParameter("@Clave", SqlDbType.UniqueIdentifier) { Value = carga.ClaveIdempotencia },
                            new SqlParameter("@FechaRegistro", SqlDbType.DateTime) { Value = carga.FechaRegistro }).ConfigureAwait(false);
                    }
                    catch (SqlException ex) when (ex.Number == 2627 || ex.Number == 2601)
                    {
                        throw new ClaveIdempotenciaRepetidaException(ex);
                    }
                    if (historia != null && historia.Count > 0)
                    {
                        foreach (EnvioHistoria fila in historia)
                        {
                            _ = db.EnviosHistorias.Add(fila);
                        }
                        _ = await db.SaveChangesAsync().ConfigureAwait(false);
                    }
                    transaccion.Commit();
                }
                catch (Exception)
                {
                    transaccion.RollbackSeguro();
                    throw;
                }
            }
        }

        private static string Recortar(string valor, int maximo) => valor == null || valor.Length <= maximo ? valor ?? string.Empty : valor.Substring(0, maximo);
    }

    /// <summary>
    /// Ariadna#63: la carga de la furgoneta. Cada repartidor escanea los bultos que se lleva: el primero que carga un bulto de un
    /// envío se lo queda (EnviosHistoria «En reparto (Nombre)»); si ya lo lleva otro, 409 con details.repartidor, salvo que
    /// confirme Reasignar (queda la traza). El mismo bulto otra vez no es un error. Repartidor = el usuario de la última carga.
    /// </summary>
    public partial class ServicioRepartoPropio
    {
        public const string MENSAJE_FALTA_SCRIPT_CARGA = "Falta lanzar el script Scripts/Issue739_CargaFurgoneta.sql (carga de la furgoneta): " +
            "hasta entonces no se pueden cargar bultos. Avise a Informática.";
        public const string CODIGO_ENVIO_DE_OTRO = "ENVIO_DE_OTRO_REPARTIDOR";
        internal const string CAMPO_HISTORIA_REPARTIDOR = "Repartidor";

        private bool CargaDisponible() => carga != null && carga.ScriptAplicado();

        // ---------------------------------------------------------------- cargar

        /// <summary>
        /// NestoAPI#759: cargar = la parada pasa a ser del que escanea. RP/NE/NR van al envío de la parada; R{traspaso}-{N}, a la
        /// parada «Reposición {tienda}» del día. Si es de otro repartidor, 409 «Este bulto no es suyo: es de la parada de X».
        /// </summary>
        public async Task<ResultadoReparto<ResultadoCargaBultoDTO>> Cargar(CargaBultoRepartoDTO peticion, string usuario, OrigenPeticionReparto origen = null)
        {
            // NestoAPI#844: con dinero de días anteriores en la caja, no se empieza a cargar
            if (ControlCaja != null && peticion != null
                && await ControlCaja.MotivoParaNoEmpezar(usuario, peticion.FechaHora).ConfigureAwait(false) is string motivo)
            {
                return ReglaCajaSinCerrar.Conflicto<ResultadoCargaBultoDTO>(motivo);
            }
            // Sugerencia 1277: un bulto de un envío interno (su movimiento Cargado es la carga)
            if (ReglasEnviosInternos.TryLeer(peticion?.Codigo, out int envioInterno, out int bultoInterno))
            {
                ResultadoReparto<ResultadoCargaBultoDTO> cargaInterno = await CargarEnvioInterno(peticion, envioInterno, bultoInterno, usuario).ConfigureAwait(false);
                Avisar(cargaInterno.Tipo, usuario, RepartoCambiadoDTO.MOTIVO_CARGA, origen);
                return cargaInterno;
            }
            ResultadoReparto<ResultadoCargaBultoDTO> resultado = EsCodigoReposicion(peticion?.Codigo, out int traspaso, out int bultoReposicion)
                && peticion.ClaveIdempotencia != Guid.Empty && !string.IsNullOrWhiteSpace(usuario)
                ? await CargarReposicion(peticion, traspaso, bultoReposicion, usuario).ConfigureAwait(false)
                : await CargarEnvio(peticion, usuario).ConfigureAwait(false);
            if (resultado.Tipo == TipoResultadoReparto.Ok)
            {
                // NestoAPI#772: además, el movimiento «Cargado» del bulto en la furgoneta (misma clave). Nunca rompe la carga.
                await AnotarCarga(peticion, resultado.Contenido, usuario).ConfigureAwait(false);
            }
            if (resultado.Tipo == TipoResultadoReparto.Ok && resultado.Contenido != null && resultado.Contenido.EnvioId > 0)
            {
                NotaParadaReparto nota = await NotaDeEnvio(resultado.Contenido.EnvioId).ConfigureAwait(false);
                if (nota != null)
                {
                    resultado.Contenido.TipoParada = nota.TipoParada;
                    resultado.Contenido.CodigoDocumento = nota.CodigoDocumento;
                }
            }
            Avisar(resultado.Tipo, usuario, RepartoCambiadoDTO.MOTIVO_CARGA, origen);
            return resultado;
        }

        private async Task<ResultadoReparto<ResultadoCargaBultoDTO>> CargarEnvio(CargaBultoRepartoDTO peticion, string usuario)
        {
            if (!repositorio.ScriptAplicado() || !CargaDisponible())
            {
                return MalCarga(TipoResultadoReparto.Invalido, !repositorio.ScriptAplicado() ? MENSAJE_FALTA_SCRIPT : MENSAJE_FALTA_SCRIPT_CARGA);
            }
            if (peticion == null || peticion.ClaveIdempotencia == Guid.Empty)
            {
                return MalCarga(TipoResultadoReparto.Invalido, "Falta la ClaveIdempotencia de la carga.");
            }
            if (string.IsNullOrWhiteSpace(usuario))
            {
                return MalCarga(TipoResultadoReparto.Invalido, "No se sabe quién carga el bulto.");
            }
            CodigoParadaResuelto resuelto = await ResolverCodigo(peticion.Codigo).ConfigureAwait(false);
            if (resuelto.Error.HasValue)
            {
                return MalCarga(resuelto.Error.Value, resuelto.Mensaje);
            }
            int numero = resuelto.Envio;
            int bulto = resuelto.Bulto;
            EnviosAgencia envio = await repositorio.LeerEnvio(numero).ConfigureAwait(false);
            if (envio == null || envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                return MalCarga(TipoResultadoReparto.NoEncontrado, $"No existe el envío {numero} del reparto propio.");
            }
            if (bulto > Math.Max((int)envio.Bultos, 1))
            {
                return MalCarga(TipoResultadoReparto.NoEncontrado,
                    $"El envío {numero} tiene {envio.Bultos} {(envio.Bultos == 1 ? "bulto" : "bultos")}: no existe el bulto {bulto}.");
            }

            // Misma clave = misma respuesta (la cola de Ariadna reintenta), aunque el envío haya cambiado después.
            CargaBultoReparto previa = await carga.LeerPorClave(peticion.ClaveIdempotencia).ConfigureAwait(false);
            if (previa != null)
            {
                return await RespuestaClaveRepetida(previa, envio, bulto).ConfigureAwait(false);
            }

            if (envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO)
            {
                return MalCarga(TipoResultadoReparto.Conflicto, $"El envío {envio.Numero} ya está entregado: no hay que cargarlo.");
            }
            if (envio.Estado != Constantes.Agencias.ESTADO_TRAMITADO && envio.Estado != Constantes.Agencias.ESTADO_INCIDENTADO)
            {
                return MalCarga(TipoResultadoReparto.Conflicto, NoEstaEnReparto(envio));
            }
            // NestoAPI#831: la etiqueta se pudo sacar antes (aplazado), pero el bulto solo se carga el día de su reparto
            if (FechaRepartoPropio.EsDeOtroDia(envio, ahora()))
            {
                return MalCarga(TipoResultadoReparto.Conflicto, FechaRepartoPropio.MensajeNoSeCargaHoy(envio));
            }

            List<CargaBultoReparto> cargas = await SinLasDescargadas(await carga.LeerCargas(new[] { envio.Numero }).ConfigureAwait(false)).ConfigureAwait(false);
            string actual = Repartidor(cargas);
            bool esSuyo = !NucleoParadasReparto.EsDeOtro(actual, usuario);
            if (!esSuyo && !peticion.Reasignar)
            {
                return NucleoParadasReparto.ConflictoDeOtro<ResultadoCargaBultoDTO>(actual);
            }
            if (esSuyo && actual != null && cargas.Any(c => c.Bulto == bulto && MismoUsuario(c.Usuario, usuario)))
            {
                // El mismo bulto otra vez (otra clave): no es un error y no se apunta dos veces.
                return ResultadoReparto<ResultadoCargaBultoDTO>.Bien(Respuesta(envio, bulto, cargas, usuario));
            }

            DateTime momento = ahora();
            var nueva = new CargaBultoReparto
            {
                EnvioId = envio.Numero,
                Bulto = bulto,
                Usuario = usuario.Trim(),
                FechaHora = peticion.FechaHora ?? momento,
                ClaveIdempotencia = peticion.ClaveIdempotencia,
                FechaRegistro = momento
            };
            var historia = new List<EnvioHistoria>();
            if (actual == null || !esSuyo)
            {
                string nombre = NombreRepartidor(usuario);
                historia.Add(new EnvioHistoria
                {
                    NumeroEnvio = envio.Numero,
                    Campo = CAMPO_HISTORIA_REPARTIDOR,
                    ValorAnterior = actual == null ? string.Empty : Recortar(NombreRepartidor(actual), NVEntities.LONGITUD_HISTORIA_ENVIO),
                    Observaciones = actual == null
                        ? $"En reparto ({nombre})"
                        : $"En reparto ({nombre}): reasignado, antes lo llevaba {NombreRepartidor(actual)}",
                    Usuario = usuario.Trim(),
                    FechaModificacion = momento
                });
            }

            try
            {
                await carga.Registrar(nueva, historia).ConfigureAwait(false);
            }
            catch (EnvioFueraDeRepartoException fuera)
            {
                // Sugerencia 1701: se ha cerrado a mano (u otro estado) mientras se leía el bulto: no se ha apuntado nada
                return MalCarga(TipoResultadoReparto.Conflicto, fuera.Estado < 0
                    ? $"Ahora mismo se está cambiando el envío {envio.Numero} en la oficina. Vuelva a leer el bulto en un momento."
                    : NoEstaEnReparto(envio.Numero, fuera.Estado));
            }
            catch (ClaveIdempotenciaRepetidaException)
            {
                // Dos peticiones a la vez con la misma clave: la otra ganó. Misma clave = misma respuesta.
                CargaBultoReparto ganadora = await carga.LeerPorClave(peticion.ClaveIdempotencia).ConfigureAwait(false);
                return ganadora != null
                    ? await RespuestaClaveRepetida(ganadora, envio, bulto).ConfigureAwait(false)
                    : MalCarga(TipoResultadoReparto.Conflicto, "Esa carga ya se está registrando. Vuelva a intentarlo.");
            }
            cargas.Add(nueva);
            return ResultadoReparto<ResultadoCargaBultoDTO>.Bien(Respuesta(envio, bulto, cargas, usuario));
        }

        // ---------------------------------------------------------------- sin cargar

        /// <summary>
        /// GET api/RepartoPropio/SinCargar: los envíos del reparto propio Tramitados con día de reparto (NestoAPI#831: FechaEntrega)
        /// <paramref name="fecha"/> (hoy por
        /// defecto) a los que les falta algún bulto por cargar (por quien lo lleva; sin repartidor, todos).
        /// </summary>
        public async Task<ResultadoReparto<List<EnvioSinCargarDTO>>> SinCargar(DateTime? fecha)
        {
            if (!repositorio.ScriptAplicado() || !CargaDisponible())
            {
                return ResultadoReparto<List<EnvioSinCargarDTO>>.Mal(TipoResultadoReparto.Invalido,
                    !repositorio.ScriptAplicado() ? MENSAJE_FALTA_SCRIPT : MENSAJE_FALTA_SCRIPT_CARGA);
            }
            DateTime dia = (fecha ?? ahora()).Date;
            List<EnviosAgencia> envios = (await repositorio.LeerEnviosEnReparto(dia, dia.AddDays(1)).ConfigureAwait(false) ?? new List<EnviosAgencia>())
                .Where(e => e.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO && e.Estado == Constantes.Agencias.ESTADO_TRAMITADO
                    && FechaRepartoPropio.DeEnvio(e) == dia) // NestoAPI#831: los del día de reparto pedido
                .ToList();
            List<CargaBultoReparto> cargas = await SinLasDescargadas(await carga.LeerCargas(envios.Select(e => e.Numero).ToList()).ConfigureAwait(false))
                .ConfigureAwait(false);
            Dictionary<int, NotaParadaReparto> notas = await NotasDe(envios.Select(e => e.Pedido)).ConfigureAwait(false);
            return ResultadoReparto<List<EnvioSinCargarDTO>>.Bien(envios
                .Select(e =>
                {
                    List<CargaBultoReparto> suyas = cargas.Where(c => c.EnvioId == e.Numero).ToList();
                    string repartidor = Repartidor(suyas);
                    NotaParadaReparto nota = e.Pedido.HasValue && notas.TryGetValue(e.Pedido.Value, out NotaParadaReparto n) ? n : null;
                    return new EnvioSinCargarDTO
                    {
                        EnvioId = e.Numero,
                        Pedido = e.Pedido,
                        Nombre = e.Nombre?.Trim(),
                        Poblacion = e.Poblacion?.Trim(),
                        Bultos = Math.Max((int)e.Bultos, 1),
                        BultosCargados = BultosCargados(suyas, repartidor),
                        Repartidor = NombreRepartidor(repartidor),
                        TipoParada = nota?.TipoParada ?? TiposParadaReparto.ENVIO,
                        CodigoDocumento = nota?.CodigoDocumento
                    };
                })
                // NestoAPI#786: una nota de cobro no tiene bultos que cargar
                .Where(e => e.BultosCargados < e.Bultos && e.TipoParada != TiposParadaReparto.NOTA_COBRO)
                .OrderBy(e => e.Poblacion, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.EnvioId)
                .ToList());
        }

        // ---------------------------------------------------------------- piezas

        /// <summary>
        /// Novedad 1284 (Miguel, 16/11/26): una carga vale hasta que ese bulto se DESCARGA. Al descargar por la tarde un envío sin
        /// entregar (Vicenta, 250953, con incidencia) la tarjeta seguía en «2 de 2 bultos cargados · Lo lleva Miguel» y la parada
        /// no volvía a «sin cargar» para otro día. No se borra nada (queda quién lo cargó): solo se dejan de contar las cargas de
        /// un bulto con un «Descargado» RP registrado después. Puro.
        /// </summary>
        internal static List<CargaBultoReparto> CargasVigentes(IEnumerable<CargaBultoReparto> cargas, IEnumerable<MovimientoBultoReparto> movimientos)
        {
            List<MovimientoBultoReparto> descargas = (movimientos ?? Enumerable.Empty<MovimientoBultoReparto>())
                .Where(m => m != null && m.EnvioId.HasValue && m.TipoCodigo == CodigoBultoFurgoneta.RP && m.Tipo == TiposMovimientoBulto.DESCARGADO)
                .ToList();
            return (cargas ?? Enumerable.Empty<CargaBultoReparto>())
                .Where(c => c != null && !descargas.Any(d => d.EnvioId == c.EnvioId && d.Bulto == c.Bulto && d.FechaRegistro >= c.FechaRegistro))
                .ToList();
        }

        /// <summary>Las cargas sin las de bultos descargados después (<see cref="CargasVigentes"/>). Si la furgoneta no está o falla, tal cual.</summary>
        private async Task<List<CargaBultoReparto>> SinLasDescargadas(List<CargaBultoReparto> cargas)
        {
            if (cargas == null || cargas.Count == 0 || !FurgonetaDisponible())
            {
                return cargas ?? new List<CargaBultoReparto>();
            }
            try
            {
                List<MovimientoBultoReparto> historia = await paradas.Furgoneta.LeerHistoria(new ConsultaMovimientosBulto
                {
                    Envios = cargas.Select(c => c.EnvioId).Distinct().ToArray()
                }).ConfigureAwait(false);
                return CargasVigentes(cargas, historia);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Furgoneta] No se pudieron descontar las cargas de bultos descargados: {ex.Message}", ex));
                return cargas;
            }
        }

        /// <summary>Repartidor y bultos cargados de cada envío de la lista (una consulta).</summary>
        private async Task CompletarCarga(List<EnvioRepartoDTO> lista)
        {
            if (lista.Count == 0)
            {
                return;
            }
            List<CargaBultoReparto> cargas = await SinLasDescargadas(await carga.LeerCargas(lista.Select(e => e.EnvioId).ToList()).ConfigureAwait(false))
                .ConfigureAwait(false);
            foreach (EnvioRepartoDTO envio in lista)
            {
                List<CargaBultoReparto> suyas = cargas.Where(c => c.EnvioId == envio.EnvioId).ToList();
                string repartidor = Repartidor(suyas);
                // NestoAPI#786: una nota de cobro no se carga: sin cargas sigue siendo del repartidor asignado (CompletarNotas)
                envio.Repartidor = NombreRepartidor(repartidor)
                    ?? (envio.TipoParada == TiposParadaReparto.NOTA_COBRO ? envio.Repartidor : null);
                envio.BultosCargados = BultosCargados(suyas, repartidor);
            }
        }

        private async Task<ResultadoReparto<ResultadoCargaBultoDTO>> RespuestaClaveRepetida(CargaBultoReparto previa, EnviosAgencia envio, int bulto)
        {
            if (previa.EnvioId != envio.Numero || previa.Bulto != bulto)
            {
                return MalCarga(TipoResultadoReparto.Conflicto, $"Esa ClaveIdempotencia ya se usó para cargar el bulto {previa.Bulto} del envío " +
                    $"{previa.EnvioId}. Cada lectura lleva su propia clave.");
            }
            List<CargaBultoReparto> cargas = await SinLasDescargadas(await carga.LeerCargas(new[] { envio.Numero }).ConfigureAwait(false)).ConfigureAwait(false);
            return ResultadoReparto<ResultadoCargaBultoDTO>.Bien(Respuesta(envio, bulto, cargas, previa.Usuario));
        }

        private static ResultadoCargaBultoDTO Respuesta(EnviosAgencia envio, int bulto, IEnumerable<CargaBultoReparto> cargas, string usuario)
            => new ResultadoCargaBultoDTO
            {
                EnvioId = envio.Numero,
                Bulto = bulto,
                Bultos = Math.Max((int)envio.Bultos, 1),
                BultosCargados = BultosCargados(cargas, usuario),
                Repartidor = NombreRepartidor(Repartidor(cargas)),
                Nombre = envio.Nombre?.Trim(),
                Poblacion = envio.Poblacion?.Trim()
            };

        /// <summary>Quién lleva el envío: el usuario de la última carga (con «Reasignar» pasa al nuevo). Null si nadie.</summary>
        internal static string Repartidor(IEnumerable<CargaBultoReparto> cargas)
            => NucleoParadasReparto.Propietario(cargas, c => c.Id, c => c.Usuario);

        /// <summary>Bultos distintos cargados por <paramref name="usuario"/> (0 sin usuario).</summary>
        internal static int BultosCargados(IEnumerable<CargaBultoReparto> cargas, string usuario)
            => NucleoParadasReparto.BultosCargados(cargas, usuario, c => c.Usuario, c => c.Bulto);

        /// <summary>Sin dominio y sin distinguir mayúsculas: «NUEVAVISION\Andre» es «andre».</summary>
        internal static bool MismoUsuario(string uno, string otro)
        {
            string a = NombreRepartidor(uno);
            string b = NombreRepartidor(otro);
            return a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>«Andre» a partir de «NUEVAVISION\Andre». Null si viene vacío.</summary>
        internal static string NombreRepartidor(string usuario)
        {
            string limpio = usuario?.Trim();
            if (string.IsNullOrEmpty(limpio))
            {
                return null;
            }
            int barra = limpio.LastIndexOf('\\');
            return barra >= 0 && barra < limpio.Length - 1 ? limpio.Substring(barra + 1) : limpio;
        }

        private static ResultadoReparto<ResultadoCargaBultoDTO> MalCarga(TipoResultadoReparto tipo, string mensaje)
            => ResultadoReparto<ResultadoCargaBultoDTO>.Mal(tipo, mensaje);
    }
}
