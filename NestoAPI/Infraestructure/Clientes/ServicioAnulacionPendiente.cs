using NestoAPI.Infraestructure.Agencias.RepartoPropio;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PedidosVenta.Permisos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// Pedir, cancelar y listar las anulaciones pendientes (Carlos 28/12/26). El permiso es el de anular a mano (lo comprueba quien llama, con
    /// <see cref="ValidadorCambioClienteComercial"/>, y llega como función: motivo del 403 o null).
    /// </summary>
    public class ServicioAnulacionPendiente
    {
        private readonly IRepositorioAnulacionPendiente repositorio;

        public ServicioAnulacionPendiente(IRepositorioAnulacionPendiente repositorio)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
        }

        /// <summary>Si se puede ofrecer: está la tabla y el interruptor encendido. Nunca lanza (ante la duda, no se ofrece).</summary>
        public bool SeOfrece()
        {
            try
            {
                return repositorio.ExisteTabla() && ReglaAnulacionPendiente.Encendido(repositorio.LeerInterruptor());
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Anulación pendiente] No se ha podido saber si se ofrece: {ex.Message}", ex));
                return false;
            }
        }

        public async Task<ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>> Pedir(string empresa, string cliente,
            PeticionAnulacionPendienteDTO peticion, string usuario, Func<string, Task<string>> motivoSinPermiso)
        {
            if (!repositorio.ExisteTabla())
            {
                return ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Error(503, ReglaAnulacionPendiente.MENSAJE_SIN_TABLA, ReglaAnulacionPendiente.CODIGO_SIN_TABLA);
            }
            if (string.IsNullOrWhiteSpace(empresa) || string.IsNullOrWhiteSpace(cliente))
            {
                return ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Error(400, "Indique la empresa y el cliente.");
            }
            empresa = empresa.Trim();
            cliente = cliente.Trim();
            string contacto = string.IsNullOrWhiteSpace(peticion?.Contacto) ? "0" : peticion.Contacto.Trim();
            string motivoNoValido = MotivoCambioEstadoCliente.MotivoParaNoGuardar(peticion?.Motivo, peticion?.Comentario);
            if (motivoNoValido != null)
            {
                return ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Error(400, motivoNoValido);
            }

            FichaAnulacionPendiente ficha = await repositorio.LeerFicha(empresa, cliente, contacto).ConfigureAwait(false);
            if (ficha == null)
            {
                return ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Error(404, $"No existe el cliente {empresa}/{cliente}/{contacto}.");
            }
            string sinPermiso = await motivoSinPermiso(contacto).ConfigureAwait(false);
            if (sinPermiso != null)
            {
                return ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Error(403, sinPermiso);
            }

            AnulacionPendienteFila viva = await repositorio.LeerPendiente(empresa, cliente, contacto).ConfigureAwait(false);
            if (viva != null)
            {
                return Respuesta(viva, true);
            }
            if (ReglaAnulacionPendiente.EstaAnulada(ficha.Estado))
            {
                return ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Error(400, $"El cliente {cliente}, contacto {contacto}, ya está anulado.");
            }
            if (!ReglaAnulacionPendiente.Encendido(repositorio.LeerInterruptor()))
            {
                return ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Error(409,
                    "Ahora mismo no se admiten peticiones para anular fichas cuando dejen de tener deuda.", ReglaAnulacionPendiente.CODIGO_APAGADA);
            }
            List<string> motivos = await repositorio.MotivosParaNoAnular(empresa, cliente).ConfigureAwait(false);
            if (motivos == null || motivos.Count == 0)
            {
                return ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Error(409,
                    $"El cliente {cliente} ya no tiene deuda ni productos sin servir: puede anularlo ahora.", ReglaAnulacionPendiente.CODIGO_SE_PUEDE_YA);
            }

            bool nueva = await repositorio.Crear(new AnulacionPendienteFila
            {
                Empresa = empresa,
                Cliente = cliente,
                Contacto = contacto,
                Motivo = MotivoCambioEstadoCliente.Normalizar(peticion?.Motivo),
                Comentario = peticion?.Comentario?.Trim(),
                Usuario = usuario
            }).ConfigureAwait(false);
            viva = await repositorio.LeerPendiente(empresa, cliente, contacto).ConfigureAwait(false);
            if (viva == null)
            {
                return ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Error(409,
                    "La petición se ha resuelto mientras se guardaba. Recargue la ficha.", ReglaAnulacionPendiente.CODIGO_YA_RESUELTA);
            }
            return Respuesta(viva, !nueva);
        }

        private static ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO> Respuesta(AnulacionPendienteFila fila, bool yaEstaba)
            => ResultadoCondicionesCliente<RespuestaAnulacionPendienteDTO>.Ok(new RespuestaAnulacionPendienteDTO
            {
                Id = fila.Id,
                Usuario = fila.Usuario,
                FechaPeticion = fila.FechaPeticion,
                YaEstaba = yaEstaba,
                Mensaje = ReglaAnulacionPendiente.Mensaje(fila, yaEstaba)
            });

        /// <summary>La cancela quien la pidió o quien podría anular la ficha. Cancelar dos veces no es un error.</summary>
        public async Task<ResultadoCondicionesCliente<AnulacionPendienteFila>> Cancelar(string empresa, string cliente, int id, string usuario,
            Func<string, Task<string>> motivoSinPermiso)
        {
            if (!repositorio.ExisteTabla())
            {
                return ResultadoCondicionesCliente<AnulacionPendienteFila>.Error(503, ReglaAnulacionPendiente.MENSAJE_SIN_TABLA, ReglaAnulacionPendiente.CODIGO_SIN_TABLA);
            }
            AnulacionPendienteFila fila = await repositorio.Leer(id).ConfigureAwait(false);
            if (fila == null || fila.Empresa?.Trim() != empresa?.Trim() || fila.Cliente?.Trim() != cliente?.Trim())
            {
                return ResultadoCondicionesCliente<AnulacionPendienteFila>.Error(404, "No existe esa petición de anulación.");
            }
            if (fila.Estado == ReglaAnulacionPendiente.CANCELADA)
            {
                return ResultadoCondicionesCliente<AnulacionPendienteFila>.Ok(fila);
            }
            if (!UsuarioAuditoriaHelper.MismaPersona(fila.Usuario, usuario))
            {
                string sinPermiso = await motivoSinPermiso(fila.Contacto).ConfigureAwait(false);
                if (sinPermiso != null)
                {
                    return ResultadoCondicionesCliente<AnulacionPendienteFila>.Error(403, sinPermiso);
                }
            }
            if (fila.Estado == ReglaAnulacionPendiente.PENDIENTE
                && await repositorio.Cerrar(id, ReglaAnulacionPendiente.CANCELADA, usuario, null).ConfigureAwait(false))
            {
                return ResultadoCondicionesCliente<AnulacionPendienteFila>.Ok(await repositorio.Leer(id).ConfigureAwait(false));
            }
            return ResultadoCondicionesCliente<AnulacionPendienteFila>.Error(409,
                $"Ya no se puede cancelar: el cliente {fila.Cliente} ya se ha anulado. Recargue la ficha.", ReglaAnulacionPendiente.CODIGO_YA_RESUELTA);
        }

        /// <summary>
        /// Las vivas que puede ver quien pregunta (<see cref="ReglaVerAnulacionesPendientes"/>). Con <paramref name="cliente"/> no se mira quién
        /// es: es la marca de la ficha que ya tiene abierta. <paramref name="leerUsuario"/> solo se llama si hace falta.
        /// </summary>
        public async Task<ResultadoCondicionesCliente<List<AnulacionPendienteDTO>>> Listar(string empresa, string cliente, string contacto,
            Func<Task<UsuarioAccesoPedido>> leerUsuario)
        {
            if (!repositorio.ExisteTabla())
            {
                return ResultadoCondicionesCliente<List<AnulacionPendienteDTO>>.Error(503, ReglaAnulacionPendiente.MENSAJE_SIN_TABLA, ReglaAnulacionPendiente.CODIGO_SIN_TABLA);
            }
            List<string> vendedores = null;
            if (string.IsNullOrWhiteSpace(cliente))
            {
                string motivo;
                (vendedores, motivo) = ReglaVerAnulacionesPendientes.Alcance(await leerUsuario().ConfigureAwait(false));
                if (motivo != null)
                {
                    return ResultadoCondicionesCliente<List<AnulacionPendienteDTO>>.Error(403, motivo, ReglaVerAnulacionesPendientes.CODIGO_SIN_PERMISO);
                }
            }
            List<AnulacionPendienteDTO> lista = (await repositorio.Listar(empresa, cliente, contacto).ConfigureAwait(false) ?? new List<AnulacionPendienteDTO>())
                .Where(a => ReglaVerAnulacionesPendientes.LaVe(a, vendedores)).ToList();
            foreach (AnulacionPendienteDTO a in lista)
            {
                a.QueLoImpide = ReglaAnulacionPendiente.QueLoImpide(a);
            }
            return ResultadoCondicionesCliente<List<AnulacionPendienteDTO>>.Ok(lista);
        }
    }

    public class ResultadoAnulacionesPendientes
    {
        /// <summary>Por qué no se ha hecho nada (sin tabla, apagado, fallo al leer); null si se han mirado.</summary>
        public string Motivo { get; set; }
        public int Anuladas { get; set; }
        /// <summary>Ya anuladas a mano o cuya ficha ya no existe.</summary>
        public int Cerradas { get; set; }
        public int Esperando { get; set; }
        public int Fallidas { get; set; }
        /// <summary>Las que llevan demasiado esperando y se han recordado hoy a quien las pidió.</summary>
        public int Recordadas { get; set; }
    }

    /// <summary>
    /// Job <see cref="JOB_ID"/>, todas las noches a las 0:30: anula las fichas pedidas que ya no tienen deuda ni productos sin servir, por el
    /// mismo camino que a mano, y avisa en la campana a quien lo pidió. Ficha a ficha: si una falla, a ELMAH y sigue; mañana se reintenta.
    /// Al final recuerda a cada persona, en UN aviso, las suyas que llevan <see cref="ReglaAnulacionPendiente.PARAMETRO_DIAS_AVISO"/> días
    /// esperando (un saldo a favor o unos apuntes que suman cero no se resuelven solos).
    /// </summary>
    public class AnulacionPendienteJobsService
    {
        public const string JOB_ID = "clientes-anulacion-pendiente";
        public const string CRON = "30 0 * * *";

        private readonly IRepositorioAnulacionPendiente repositorio;
        private readonly Func<IServicioNotificacionesPush> notificaciones;
        private readonly Action<Exception> registrar;
        private readonly Func<DateTime> ahora;

        internal AnulacionPendienteJobsService(IRepositorioAnulacionPendiente repositorio, Func<IServicioNotificacionesPush> notificaciones,
            Action<Exception> registrar = null, Func<DateTime> ahora = null)
        {
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.notificaciones = notificaciones ?? throw new ArgumentNullException(nameof(notificaciones));
            this.registrar = registrar ?? (ex => ElmahHelper.Log(ex));
            this.ahora = ahora ?? (() => DateTime.Now);
        }

        /// <summary>Punto de entrada de Hangfire. Sin reintentos: lo que falle se vuelve a mirar mañana.</summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task Ejecutar()
        {
            _ = await new AnulacionPendienteJobsService(new RepositorioAnulacionPendienteSql(), () => new ServicioNotificacionesPush())
                .EjecutarAsync().ConfigureAwait(false);
        }

        /// <summary>Nunca lanza.</summary>
        public async Task<ResultadoAnulacionesPendientes> EjecutarAsync()
        {
            var resultado = new ResultadoAnulacionesPendientes();
            List<AnulacionPendienteFila> pendientes;
            try
            {
                if (!repositorio.ExisteTabla())
                {
                    resultado.Motivo = "Falta la tabla ClientesAnulacionPendiente.";
                    return resultado;
                }
                if (!ReglaAnulacionPendiente.Encendido(repositorio.LeerInterruptor()))
                {
                    resultado.Motivo = $"Apagado ({ReglaAnulacionPendiente.PARAMETRO}).";
                    return resultado;
                }
                pendientes = await repositorio.LeerPendientes().ConfigureAwait(false) ?? new List<AnulacionPendienteFila>();
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Anulación pendiente] No se han podido leer las peticiones: {ex.Message}", ex));
                resultado.Motivo = ex.Message;
                return resultado;
            }

            var esperando = new List<AnulacionEsperando>();
            foreach (AnulacionPendienteFila fila in pendientes)
            {
                try
                {
                    await Resolver(fila, resultado, esperando).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    resultado.Fallidas++;
                    registrar(new Exception($"[Anulación pendiente] No se ha podido anular el cliente {fila.Empresa}/{fila.Cliente}/{fila.Contacto} (petición {fila.Id}); mañana se vuelve a intentar: {ex.Message}", ex));
                }
            }
            await RecordarLasQueEsperan(esperando, resultado).ConfigureAwait(false);
            return resultado;
        }

        /// <summary>
        /// Un aviso por persona con todas las suyas que tocan; cada petición, una vez cada N días (rastro en Modificaciones). Si no se sabe de
        /// cuáles se avisó ya, hoy no se avisa; si falla el aviso de alguien, las suyas no se apuntan y mañana se reintenta. Nunca lanza.
        /// </summary>
        private async Task RecordarLasQueEsperan(List<AnulacionEsperando> esperando, ResultadoAnulacionesPendientes resultado)
        {
            try
            {
                DateTime hoy = ahora().Date;
                int dias = esperando.Count == 0 ? 0 : ReglaAnulacionPendiente.DiasAviso(repositorio.LeerDiasAviso());
                List<AnulacionEsperando> viejas = esperando.Where(e => ReglaAnulacionPendiente.TocaAvisar(e.Fila, hoy, dias, null)).ToList();
                if (viejas.Count == 0)
                {
                    return;
                }
                HashSet<int> avisadas = await repositorio.AvisadasDesde(ReglaAnulacionPendiente.AvisadasDesde(hoy, dias)).ConfigureAwait(false);
                foreach (IGrouping<string, AnulacionEsperando> suyas in viejas.Where(e => ReglaAnulacionPendiente.TocaAvisar(e.Fila, hoy, dias, avisadas))
                    .GroupBy(e => AvisosFurgonetaSinDescargar.ConDominio(e.Fila.Usuario), StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        await notificaciones().GuardarEnBuzonDeUsuario(suyas.Key, Constantes.Aplicaciones.NESTO,
                            ReglaAnulacionPendiente.AvisoEspera(suyas.ToList())).ConfigureAwait(false);
                        await repositorio.MarcarAvisadas(suyas.Select(e => e.Fila)).ConfigureAwait(false);
                        resultado.Recordadas += suyas.Count();
                    }
                    catch (Exception ex)
                    {
                        registrar(new Exception($"[Anulación pendiente] No se ha podido recordar a {suyas.Key} las peticiones que siguen esperando: {ex.Message}", ex));
                    }
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Anulación pendiente] No se han podido recordar las peticiones que siguen esperando: {ex.Message}", ex));
            }
        }

        private async Task Resolver(AnulacionPendienteFila fila, ResultadoAnulacionesPendientes resultado, List<AnulacionEsperando> esperando)
        {
            FichaAnulacionPendiente ficha = await repositorio.LeerFicha(fila.Empresa, fila.Cliente, fila.Contacto).ConfigureAwait(false);
            if (ficha == null)
            {
                _ = await repositorio.Cerrar(fila.Id, ReglaAnulacionPendiente.CANCELADA, ReglaAnulacionPendiente.USUARIO_SISTEMA, ReglaAnulacionPendiente.DETALLE_SIN_FICHA).ConfigureAwait(false);
                resultado.Cerradas++;
                return;
            }
            if (ReglaAnulacionPendiente.EstaAnulada(ficha.Estado))
            {
                _ = await repositorio.Cerrar(fila.Id, ReglaAnulacionPendiente.ANULADO, ReglaAnulacionPendiente.USUARIO_SISTEMA, ReglaAnulacionPendiente.DETALLE_A_MANO).ConfigureAwait(false);
                resultado.Cerradas++;
                return;
            }
            List<string> motivos = await repositorio.MotivosParaNoAnular(fila.Empresa, fila.Cliente).ConfigureAwait(false);
            if (motivos != null && motivos.Any())
            {
                resultado.Esperando++;
                esperando.Add(new AnulacionEsperando { Fila = fila, Nombre = ficha.Nombre, Motivos = motivos });
                return;
            }
            if (await repositorio.Anular(fila, () => Avisar(fila, ficha.Nombre)).ConfigureAwait(false))
            {
                resultado.Anuladas++;
            }
        }

        /// <summary>Con la ficha ya anulada: si el aviso falla, a ELMAH y nada más.</summary>
        private async Task Avisar(AnulacionPendienteFila fila, string nombre)
        {
            try
            {
                await notificaciones().GuardarEnBuzonDeUsuario(AvisosFurgonetaSinDescargar.ConDominio(fila.Usuario), Constantes.Aplicaciones.NESTO,
                    ReglaAnulacionPendiente.Aviso(fila, nombre)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"[Anulación pendiente] El cliente {fila.Cliente} se ha anulado, pero no se ha podido avisar a {fila.Usuario}: {ex.Message}", ex));
            }
        }
    }
}
