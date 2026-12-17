using NestoAPI.Infraestructure.Exceptions;
using NestoAPI.Infraestructure.PedidosVenta;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Security.Principal;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Agencias.Perdidos
{
    /// <summary>A quién se avisa (campana y push, nunca urgente). Nunca lanza.</summary>
    public interface IAvisosEnviosPerdidos
    {
        Task AvisarVendedorAsync(string empresa, int pedido, NotificacionPushDTO notificacion);
        Task AvisarAdministracionAsync(NotificacionPushDTO notificacion);
    }

    /// <summary>Por el mismo mecanismo que los avisos del circuito de devoluciones (<see cref="AvisosEntregaTrasDevolucion"/>).</summary>
    public class AvisosEnviosPerdidos : IAvisosEnviosPerdidos
    {
        public const string TIPO_NOTIFICACION = "EnvioPerdido";

        private readonly NVEntities db;
        private readonly IAvisosEntregaTrasDevolucion avisos;

        public AvisosEnviosPerdidos(NVEntities db, IAvisosEntregaTrasDevolucion avisos = null)
        {
            this.db = db;
            this.avisos = avisos ?? new AvisosEntregaTrasDevolucion();
        }

        public async Task AvisarVendedorAsync(string empresa, int pedido, NotificacionPushDTO notificacion)
        {
            try
            {
                ComercialesPedido comerciales = new LectorComercialesPedido(db).Leer(empresa, pedido);
                List<string> usuarios = (comerciales?.Comerciales ?? new List<ComercialPedido>()).SelectMany(c => c.Usuarios ?? new List<string>()).ToList();
                if (usuarios.Count == 0 && !string.IsNullOrWhiteSpace(comerciales?.UsuarioPedido))
                {
                    usuarios.Add(comerciales.UsuarioPedido);
                }
                await avisos.AvisarPersonasAsync(usuarios, notificacion).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envío perdido] No se ha podido avisar al vendedor del pedido {pedido}: {ex.Message}", ex));
            }
        }

        public async Task AvisarAdministracionAsync(NotificacionPushDTO notificacion)
        {
            try
            {
                await avisos.AvisarAdministracionAsync(null, notificacion, null).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envío perdido] No se ha podido avisar a Administración: {ex.Message}", ex));
            }
        }

        public static NotificacionPushDTO Notificacion(string titulo, string cuerpo, int envio, int? pedido) => new NotificacionPushDTO
        {
            Titulo = titulo,
            Cuerpo = cuerpo,
            Tipo = TIPO_NOTIFICACION,
            Datos = new Dictionary<string, string>
            {
                ["tipo"] = TIPO_NOTIFICACION,
                ["envio"] = envio.ToString(CultureInfo.InvariantCulture),
                ["pedido"] = pedido?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
            }
        };
    }

    /// <summary>
    /// Envíos que pierde la agencia (Carlos 17/12/26): el circuito entero. La factura del cliente no se toca; se repone con una NOTA DE
    /// ENTREGA ya facturada y el coste va al gasto de la agencia; se reclama a la agencia y solo lo que acepta se le carga. Las reglas en
    /// <see cref="ReglasEnvioPerdido"/>, las lecturas en <see cref="IDatosEnviosPerdidos"/> y las escrituras (todo o nada) en
    /// <see cref="IEscrituraEnviosPerdidos"/>.
    /// </summary>
    public class ServicioEnviosPerdidos
    {
        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        internal const string MENSAJE_SIN_SCRIPT = "Falta lanzar el script Scripts/EnviosAgenciaPerdidos.sql (la tabla dbo.EnviosAgenciaPerdidos y el diario _PerdAgen en dbo.Diarios): todavía no se puede dar un envío por perdido.";

        internal const string MENSAJE_ABONAR_PENDIENTE = "Abonar un envío perdido todavía no se puede hacer desde aquí: la rectificativa tendría que salir por " +
            "el mismo camino que «Copiar factura» pero SIN devolver la mercancía al stock (lo perdido no vuelve), y ese camino hoy siempre mete las " +
            "líneas en el almacén. Use «Reponer» o, si el cliente no quiere la mercancía, hable con Administración.";


        private readonly IDatosEnviosPerdidos datos;
        private readonly IEscrituraEnviosPerdidos escritura;
        private readonly IAvisosEnviosPerdidos avisos;
        private readonly Func<DateTime> hoy;

        public ServicioEnviosPerdidos(IDatosEnviosPerdidos datos, IEscrituraEnviosPerdidos escritura, IAvisosEnviosPerdidos avisos, Func<DateTime> hoy = null)
        {
            this.datos = datos ?? throw new ArgumentNullException(nameof(datos));
            this.escritura = escritura ?? throw new ArgumentNullException(nameof(escritura));
            this.avisos = avisos;
            this.hoy = hoy ?? (() => DateTime.Today);
        }

        /// <summary>Anula el reenvío (#699) pendiente: (origen, nuevo, usuario, observaciones) → anulado. Null = no se anula (solo se avisa).</summary>
        internal Func<int, int, string, string, Task<bool>> AnularReenvioPendiente { get; set; }

        /// <summary>Lo que se sabe de un envío para decidir (GET y POST comparten esto).</summary>
        private class Analisis
        {
            public EnviosAgencia Envio { get; set; }
            public string NombreAgencia { get; set; }
            public EnvioPerdidoDTO Registro { get; set; }
            public MotivoEnvioPerdido Motivo { get; set; }
            public string Empresa { get; set; }
            public List<LineaEnvioPerdidoLeida> Lineas { get; set; } = new List<LineaEnvioPerdidoLeida>();
            public List<string> Facturas { get; set; } = new List<string>();
            public List<EfectoEnvioPerdidoLeido> Retenibles { get; set; } = new List<EfectoEnvioPerdidoLeido>();
            public string Cuenta { get; set; }
            public List<int> Pendientes { get; set; } = new List<int>();
            public List<string> Avisos { get; set; } = new List<string>();
        }

        private async Task<Analisis> AnalizarAsync(EnviosAgencia envio)
        {
            var a = new Analisis { Envio = envio, Empresa = envio.Empresa?.Trim() };
            a.NombreAgencia = ReglasEnvioPerdido.NombreAgencia(await datos.NombreAgenciaAsync(envio.Agencia).ConfigureAwait(false), envio.Agencia);
            a.Registro = datos.Perdidos.TablaDisponible() ? await datos.Perdidos.LeerAsync(envio.Numero).ConfigureAwait(false) : null;
            a.Motivo = ReglasEnvioPerdido.MotivoNoPuede(new SituacionEnvioPerdido
            {
                Envio = envio.Numero,
                Pedido = envio.Pedido,
                Agencia = envio.Agencia,
                Estado = envio.Estado,
                Reembolso = envio.Reembolso,
                Registrado = a.Registro != null,
                HaVuelto = await datos.HaVueltoAsync(envio.Numero).ConfigureAwait(false),
                AbonoHecho = await datos.AbonoHechoAsync(envio.Numero).ConfigureAwait(false)
            });
            a.Cuenta = ReglasEnvioPerdido.CuentaGasto(datos.LeerParametro(ReglasEnvioPerdido.PARAMETRO_CUENTA + envio.Agencia.ToString(CultureInfo.InvariantCulture)), envio.Agencia);
            if (!envio.Pedido.HasValue)
            {
                return a;
            }
            int pedido = envio.Pedido.Value;
            List<int> pickings = await datos.PickingsAsync(envio.Numero).ConfigureAwait(false) ?? new List<int>();
            var empresas = new[] { envio.Empresa, Constantes.Empresas.EMPRESA_POR_DEFECTO, Constantes.Empresas.EMPRESA_ESPEJO_POR_DEFECTO };
            SeleccionLineasEnvio seleccion = ReglasLineasEnvio.Seleccionar(await datos.LineasDelPedidoAsync(empresas, pedido).ConfigureAwait(false), pickings);
            a.Avisos.AddRange(seleccion.Avisos);
            List<string> empresasLineas = seleccion.Lineas.Select(l => l.Empresa).Distinct().ToList();
            if (empresasLineas.Count > 1)
            {
                a.Motivo = a.Motivo ?? new MotivoEnvioPerdido
                {
                    Codigo = CodigosEnvioPerdido.VARIAS_EMPRESAS,
                    Mensaje = $"Lo que salió en el envío {envio.Numero} está en dos empresas ({string.Join(" y ", empresasLineas)}): hable con Administración."
                };
                return a;
            }
            if (empresasLineas.Count == 1)
            {
                a.Empresa = empresasLineas[0];
            }
            a.Lineas = ReglasEnvioPerdido.LineasDeProducto(await datos.DetalleLineasAsync(a.Empresa, pedido,
                seleccion.Lineas.Select(l => l.NumeroOrden)).ConfigureAwait(false));
            if (a.Lineas.Count == 0)
            {
                a.Motivo = a.Motivo ?? new MotivoEnvioPerdido
                {
                    Codigo = CodigosEnvioPerdido.SIN_LINEAS,
                    Mensaje = $"No se sabe qué productos salieron en el envío {envio.Numero}: no hay nada que reponer."
                };
            }
            a.Facturas = seleccion.Facturas.Select(f => f.Factura).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct().ToList();
            var efectos = new List<EfectoEnvioPerdidoLeido>();
            foreach (string factura in a.Facturas)
            {
                List<int> otros = await datos.OtrosPedidosDeLaFacturaAsync(a.Empresa, factura, pedido).ConfigureAwait(false) ?? new List<int>();
                if (otros.Count > 0)
                {
                    a.Avisos.Add(ReglasEnvioPerdido.AvisoFacturaConOtrosPedidos(factura, otros));
                    continue;
                }
                efectos.AddRange(await datos.EfectosAsync(a.Empresa, new[] { factura }).ConfigureAwait(false) ?? new List<EfectoEnvioPerdidoLeido>());
            }
            a.Retenibles = ReglasEnvioPerdido.Retenibles(efectos, a.Avisos);
            a.Pendientes = (await datos.EnviosPendientesDelPedidoAsync(a.Empresa, pedido).ConfigureAwait(false) ?? new List<int>())
                .Where(n => n != envio.Numero).ToList();
            foreach (int pendiente in a.Pendientes)
            {
                a.Avisos.Add($"El pedido tiene el envío {pendiente} sin tramitar: si era para volver a mandar lo perdido, sobra (la reposición va en la nota). " +
                    "Si es un reenvío del circuito de devoluciones, se anula al registrar; si no, bórrelo a mano.");
            }
            return a;
        }

        // ---------------------------------------------------------------- GET …/{id}/Perdido

        public async Task<ResultadoCircuito<EnvioPerdidoPreparacionDTO>> PrepararAsync(int id)
        {
            EnviosAgencia envio = await datos.LeerEnvioAsync(id).ConfigureAwait(false);
            if (envio == null)
            {
                return ResultadoCircuito<EnvioPerdidoPreparacionDTO>.NoEncontrado(id);
            }
            Analisis a = await AnalizarAsync(envio).ConfigureAwait(false);
            bool scriptListo = datos.Perdidos.TablaDisponible() && await datos.DiarioDisponibleAsync(a.Empresa ?? envio.Empresa).ConfigureAwait(false);
            var dto = new EnvioPerdidoPreparacionDTO
            {
                Envio = envio.Numero,
                Pedido = envio.Pedido,
                Cliente = envio.Cliente?.Trim(),
                Contacto = envio.Contacto?.Trim(),
                Nombre = envio.Nombre?.Trim(),
                Agencia = envio.Agencia,
                NombreAgencia = a.NombreAgencia,
                AgenciaPerdio = a.NombreAgencia,
                Registrado = a.Registro != null,
                PuedeRegistrar = a.Motivo == null && scriptListo,
                MotivoNoPuede = a.Motivo?.Mensaje ?? (scriptListo ? null : MENSAJE_SIN_SCRIPT),
                CodigoNoPuede = a.Motivo?.Codigo ?? (scriptListo ? null : CodigosEnvioPerdido.SIN_SCRIPT),
                Lineas = a.Lineas.Select(l => new EnvioPerdidoLineaDTO
                {
                    NumeroOrden = l.NumeroOrden,
                    Producto = l.Producto,
                    Texto = l.Texto,
                    Cantidad = l.Cantidad,
                    Coste = ReglasEnvioPerdido.CosteUnitario(l),
                    Disponible = l.Disponible
                }).ToList(),
                Facturas = a.Facturas,
                EfectosARetener = a.Retenibles.Select(ReglasEnvioPerdido.Dto).ToList(),
                CuentaCoste = a.Cuenta,
                NombreCuentaCoste = await datos.NombreCuentaAsync(a.Empresa, a.Cuenta).ConfigureAwait(false),
                Avisos = a.Avisos,
                Registro = a.Registro == null ? null : (await CompletarAsync(new List<EnvioPerdidoDTO> { a.Registro }).ConfigureAwait(false)).First()
            };
            dto.Coste = ReglasEnvioPerdido.Coste(a.Lineas.Select(l => new LineaAReponer { Linea = l, Cantidad = l.Cantidad }));
            foreach (EnvioPerdidoLineaDTO l in dto.Lineas.Where(x => x.Disponible.HasValue && x.Disponible.Value < x.Cantidad))
            {
                dto.Avisos.Add($"De {l.Producto} hay {l.Disponible} disponibles y hacen falta {l.Cantidad}: la nota saldrá cuando llegue lo que falta (va todo junto).");
            }
            return ResultadoCircuito<EnvioPerdidoPreparacionDTO>.Correcto(dto);
        }

        // ---------------------------------------------------------------- POST …/{id}/Perdido

        public async Task<ResultadoCircuito<EnvioPerdidoResultadoDTO>> RegistrarAsync(int id, EnvioPerdidoPeticionDTO peticion, string usuario)
        {
            peticion = peticion ?? new EnvioPerdidoPeticionDTO();
            if (!peticion.Ensayo && !datos.Perdidos.TablaDisponible())
            {
                return SinScript<EnvioPerdidoResultadoDTO>();
            }
            string solucion = SolucionesEnvioPerdido.Normalizar(peticion.Solucion);
            if (solucion == null)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Invalido, CodigosEnvioPerdido.PETICION_INVALIDA, "Diga si se repone o se abona (Solucion: «Reponer» o «Abonar»).");
            }
            EnviosAgencia envio = await datos.LeerEnvioAsync(id).ConfigureAwait(false);
            if (envio == null)
            {
                return ResultadoCircuito<EnvioPerdidoResultadoDTO>.NoEncontrado(id);
            }
            Analisis a = await AnalizarAsync(envio).ConfigureAwait(false);
            if (a.Motivo != null)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, a.Motivo.Codigo, a.Motivo.Mensaje);
            }
            if (solucion == SolucionesEnvioPerdido.ABONAR)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, CodigosEnvioPerdido.ABONAR_PENDIENTE, MENSAJE_ABONAR_PENDIENTE);
            }
            if (!peticion.Ensayo && !await datos.DiarioDisponibleAsync(a.Empresa).ConfigureAwait(false))
            {
                return SinScript<EnvioPerdidoResultadoDTO>();
            }
            List<LineaAReponer> lineas = ReglasEnvioPerdido.Elegir(a.Lineas, peticion.Lineas, out string errorLineas);
            if (lineas == null)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Invalido, CodigosEnvioPerdido.LINEAS_INVALIDAS, errorLineas);
            }
            Dictionary<string, string> cuentasVariacion = await datos.CuentasVariacionAsync(a.Empresa, lineas.Select(l => l.Linea.Grupo)).ConfigureAwait(false);
            var cabecera = new ReglasEnvioPerdido.CabeceraAsiento { Empresa = a.Empresa, Envio = envio.Numero, Pedido = envio.Pedido.Value, Usuario = usuario, Hoy = hoy() };
            if (ReglasEnvioPerdido.AsientoCoste(cabecera, a.Cuenta, lineas, cuentasVariacion, false, out string errorCuenta) == null)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, CodigosEnvioPerdido.SIN_CUENTA, errorCuenta);
            }
            decimal coste = ReglasEnvioPerdido.Coste(lineas);
            List<EfectoEnvioPerdidoLeido> retener = peticion.RetenerRecibo ? a.Retenibles : new List<EfectoEnvioPerdidoLeido>();
            var registro = new EnvioPerdidoDTO
            {
                Envio = envio.Numero,
                Empresa = a.Empresa,
                Pedido = envio.Pedido.Value,
                Cliente = envio.Cliente?.Trim(),
                Contacto = envio.Contacto?.Trim(),
                Agencia = envio.Agencia,
                Solucion = solucion,
                Estado = EstadosEnvioPerdido.REGISTRADO,
                Coste = coste,
                FechaEnvio = envio.Fecha,
                CuentaCoste = a.Cuenta,
                Lineas = lineas.Select(l => new LineaPerdida
                {
                    NumeroOrden = l.Linea.NumeroOrden,
                    Producto = l.Linea.Producto,
                    Texto = ReglasEnvioPerdido.Recortar(l.Linea.Texto, 50),
                    Cantidad = l.Cantidad,
                    CosteUnitario = l.CosteUnitario,
                    Grupo = l.Linea.Grupo
                }).ToList(),
                Motivo = peticion.Motivo,
                UsuarioRegistro = usuario
            };
            var resultado = new EnvioPerdidoResultadoDTO
            {
                Ensayo = peticion.Ensayo,
                Envio = envio.Numero,
                Solucion = solucion,
                Coste = coste,
                Avisos = a.Avisos,
                EfectosRetenidos = retener.Select(ReglasEnvioPerdido.Dto).ToList()
            };
            if (!peticion.RetenerRecibo && a.Retenibles.Count > 0)
            {
                resultado.Avisos.Add("No se retiene ningún recibo: lo ha pedido así.");
            }
            string unidades = lineas.Sum(l => l.Cantidad) == 1 ? "1 unidad" : $"{lineas.Sum(l => l.Cantidad)} unidades";
            if (peticion.Ensayo)
            {
                resultado.Mensaje = $"Se repondrían {unidades} en una nota de entrega (sin facturar, todo junto)" +
                    (coste > 0 ? $"; el coste iría al gasto de {a.NombreAgencia} (cuenta {a.Cuenta})" : "; sin coste que apuntar") +
                    (retener.Count > 0 ? $"; se retendrían {retener.Count} recibos hasta que llegue." : ".");
                return ResultadoCircuito<EnvioPerdidoResultadoDTO>.Correcto(resultado);
            }

            RegistroPerdidoHecho hecho;
            try
            {
                hecho = await escritura.RegistrarReponerAsync(new PlanReponerPerdido
                {
                    Registro = registro,
                    NombreAgencia = a.NombreAgencia,
                    Lineas = lineas,
                    CuentaGasto = a.Cuenta,
                    CuentasVariacion = cuentasVariacion,
                    EfectosARetener = retener,
                    Usuario = usuario,
                    Hoy = hoy()
                }).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, ex.Context?.ErrorCode, ex.Message);
            }
            resultado.NotaReposicion = hecho.Nota;
            resultado.AsientoCoste = hecho.Asiento;
            resultado.EfectosRetenidos = hecho.Retenidos.Select(ReglasEnvioPerdido.Dto).ToList();
            resultado.Avisos.AddRange(hecho.Avisos);
            resultado.Avisos.AddRange(await AnularReenviosPendientesAsync(envio.Numero, a.Pendientes, hecho.Nota, usuario).ConfigureAwait(false));
            resultado.Mensaje = $"Envío {envio.Numero} dado por perdido. Se repone en la nota {hecho.Nota} ({unidades})" +
                (hecho.Asiento.HasValue ? $"; el coste, al gasto de {a.NombreAgencia} en el asiento {hecho.Asiento}" : string.Empty) +
                (hecho.Retenidos.Count > 0 ? $"; {hecho.Retenidos.Count} recibos retenidos hasta que llegue." : ".");
            if (avisos != null)
            {
                await avisos.AvisarVendedorAsync(a.Empresa, envio.Pedido.Value, AvisosEnviosPerdidos.Notificacion(
                    $"{a.NombreAgencia} ha perdido un envío del pedido {envio.Pedido}",
                    ReglasEnvioPerdido.TextoAvisoVendedor(a.NombreAgencia, envio.Pedido.Value, envio.Nombre, hecho.Nota), envio.Numero, envio.Pedido)).ConfigureAwait(false);
            }
            resultado.Registro = (await CompletarAsync(new List<EnvioPerdidoDTO> { await datos.Perdidos.LeerAsync(envio.Numero).ConfigureAwait(false) }
                .Where(r => r != null).ToList()).ConfigureAwait(false)).FirstOrDefault();
            return ResultadoCircuito<EnvioPerdidoResultadoDTO>.Correcto(resultado);
        }

        /// <summary>Los envíos sin tramitar del pedido: si son un reenvío (#699), se anulan por su camino; si no, solo se avisa. Nunca lanza.</summary>
        private async Task<List<string>> AnularReenviosPendientesAsync(int perdido, List<int> pendientes, int nota, string usuario)
        {
            var mensajes = new List<string>();
            foreach (int pendiente in pendientes)
            {
                try
                {
                    int? origen = await datos.OrigenDelReenvioAsync(pendiente).ConfigureAwait(false);
                    if (origen.HasValue && AnularReenvioPendiente != null
                        && await AnularReenvioPendiente(origen.Value, pendiente, usuario, $"Sobra: el envío {perdido} se da por perdido y se repone en la nota {nota}.").ConfigureAwait(false))
                    {
                        mensajes.Add($"Se ha anulado el reenvío {pendiente} (sin tramitar): la reposición va en la nota {nota}.");
                    }
                    else
                    {
                        mensajes.Add($"El envío {pendiente} del pedido sigue sin tramitar: si no hace falta, bórrelo.");
                    }
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"[Envío perdido] No se ha podido anular el reenvío {pendiente}: {ex.Message}", ex));
                    mensajes.Add($"No se ha podido anular el envío {pendiente}: bórrelo a mano si no hace falta.");
                }
            }
            return mensajes;
        }

        // ---------------------------------------------------------------- GET Perdidos

        /// <summary>Con <paramref name="soloAbiertos"/>, solo aquellos cuya reposición aún no se ha entregado.</summary>
        public async Task<List<EnvioPerdidoDTO>> ListarAsync(bool soloAbiertos)
        {
            List<EnvioPerdidoDTO> filas = await datos.Perdidos.ListarAsync(soloAbiertos).ConfigureAwait(false) ?? new List<EnvioPerdidoDTO>();
            filas = await CompletarAsync(filas).ConfigureAwait(false);
            return soloAbiertos ? filas.Where(f => !f.ReposicionTerminada).ToList() : filas;
        }

        /// <summary>Lo perdido por agencia y producto, por la fecha del envío perdido (control de productos). Sin la tabla, vacía.</summary>
        public async Task<List<EnvioPerdidoProductoDTO>> ProductosAsync(DateTime desde, DateTime hasta, int? agencia)
        {
            List<EnvioPerdidoDTO> filas = await datos.Perdidos.ListarEntreAsync(desde, hasta, agencia).ConfigureAwait(false) ?? new List<EnvioPerdidoDTO>();
            if (filas.Count == 0)
            {
                return new List<EnvioPerdidoProductoDTO>();
            }
            Dictionary<int, string> agencias = await datos.NombresAgenciasAsync().ConfigureAwait(false) ?? new Dictionary<int, string>();
            Dictionary<string, string> nombres = await datos.NombresProductosAsync(filas.SelectMany(f => f.Lineas ?? new List<LineaPerdida>()).Select(l => l.Producto))
                .ConfigureAwait(false) ?? new Dictionary<string, string>();
            return ReglasEnvioPerdido.ProductosPorAgencia(filas, n => agencias.TryGetValue(n, out string nombre) ? nombre : null, nombres);
        }

        /// <summary>Lo que añade la lista, con tres lecturas para todas las filas.</summary>
        internal async Task<List<EnvioPerdidoDTO>> CompletarAsync(List<EnvioPerdidoDTO> filas)
        {
            if (filas == null || filas.Count == 0)
            {
                return filas ?? new List<EnvioPerdidoDTO>();
            }
            Dictionary<int, EnviosAgencia> envios = await datos.EnviosAsync(filas.Select(f => f.Envio)).ConfigureAwait(false) ?? new Dictionary<int, EnviosAgencia>();
            Dictionary<int, string> agencias = await datos.NombresAgenciasAsync().ConfigureAwait(false) ?? new Dictionary<int, string>();
            Dictionary<int, SituacionNotaReposicion> notas = await datos.NotasAsync(filas.Where(f => f.NotaReposicion.HasValue).Select(f => f.NotaReposicion.Value))
                .ConfigureAwait(false) ?? new Dictionary<int, SituacionNotaReposicion>();
            // «Ha vuelto»: el diario de productos, una lectura por empresa (solo si alguna fila podría)
            var diarioProductos = new Dictionary<string, bool>();
            foreach (string empresa in filas.Where(ReglasEnvioPerdido.PuedeAparecer).Select(f => f.Empresa?.Trim() ?? string.Empty).Distinct())
            {
                diarioProductos[empresa] = await datos.DiarioProductosDisponibleAsync(empresa).ConfigureAwait(false);
            }
            foreach (EnvioPerdidoDTO f in filas)
            {
                envios.TryGetValue(f.Envio, out EnviosAgencia envio);
                agencias.TryGetValue(f.Agencia, out string nombreAgencia);
                SituacionNotaReposicion nota = f.NotaReposicion.HasValue && notas.TryGetValue(f.NotaReposicion.Value, out SituacionNotaReposicion n) ? n : null;
                f.Nombre = envio?.Nombre?.Trim();
                f.NombreAgencia = ReglasEnvioPerdido.NombreAgencia(nombreAgencia, f.Agencia);
                f.EnvioReposicion = nota?.Envio;
                f.EstadoReposicion = ReglasEnvioPerdido.EstadoReposicion(f, nota?.Existe ?? false, nota?.Envio, nota?.EstadoEnvio, nota?.FechaEntregaEnvio);
                f.ReposicionTerminada = ReglasEnvioPerdido.ReposicionTerminada(f, nota?.Existe ?? false, nota?.EstadoEnvio);
                f.FechaEnvio = f.FechaEnvio ?? envio?.Fecha;
                f.PuedeAparecer = ReglasEnvioPerdido.PuedeAparecer(f);
                f.MotivoNoPuedeHaVuelto = ReglasEnvioPerdido.MotivoNoPuedeHaVuelto(f,
                    diarioProductos.TryGetValue(f.Empresa?.Trim() ?? string.Empty, out bool hayDiario) && hayDiario);
                f.PuedeHaVuelto = f.MotivoNoPuedeHaVuelto == null;
            }
            return filas;
        }

        // ---------------------------------------------------------------- Aparecido

        public async Task<ResultadoCircuito<EnvioPerdidoResultadoDTO>> AparecidoAsync(int id, EnvioPerdidoAparecidoDTO peticion, string usuario)
        {
            peticion = peticion ?? new EnvioPerdidoAparecidoDTO();
            string que = AparicionesEnvioPerdido.Normalizar(peticion.Que);
            if (que == null)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Invalido, CodigosEnvioPerdido.PETICION_INVALIDA,
                    "Diga qué ha pasado (Que: «AntesDeReponer», «HaVuelto» o «Entregado»).");
            }
            if (!datos.Perdidos.TablaDisponible())
            {
                return SinScript<EnvioPerdidoResultadoDTO>();
            }
            EnvioPerdidoDTO registro = await datos.Perdidos.LeerAsync(id).ConfigureAwait(false);
            if (registro == null)
            {
                return NoRegistrado(id);
            }
            if (!ReglasEnvioPerdido.PuedeAparecer(registro))
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, CodigosEnvioPerdido.PASO_NO_PERMITIDO,
                    $"El envío perdido {id} ya tiene apuntado que ha aparecido o está anulado.");
            }
            string nombreAgencia = ReglasEnvioPerdido.NombreAgencia(await datos.NombreAgenciaAsync(registro.Agencia).ConfigureAwait(false), registro.Agencia);
            var resultado = new EnvioPerdidoResultadoDTO
            {
                Ensayo = peticion.Ensayo,
                Envio = id,
                Solucion = registro.Solucion,
                NotaReposicion = registro.NotaReposicion,
                AsientoCoste = registro.AsientoCoste,
                Coste = registro.Coste
            };
            if (que == AparicionesEnvioPerdido.HA_VUELTO)
            {
                ResultadoCircuito<EnvioPerdidoResultadoDTO> vuelta = await HaVueltoAsync(registro, peticion, nombreAgencia, usuario, resultado).ConfigureAwait(false);
                if (vuelta != null)
                {
                    return vuelta;
                }
            }
            else if (que == AparicionesEnvioPerdido.ENTREGADO)
            {
                string texto = $"La agencia ha acabado entregando el envío {id} (pedido {registro.Pedido}) que se dio por perdido, y la reposición " +
                    (registro.NotaReposicion.HasValue ? $"(nota {registro.NotaReposicion}) " : string.Empty) +
                    "también le llega: el cliente tiene la mercancía dos veces. Hay que pedirle que devuelva una o facturársela.";
                if (peticion.Ensayo)
                {
                    resultado.Mensaje = "Se apuntaría que ha aparecido entregado y se avisaría al vendedor y a Administración: " + texto;
                    return ResultadoCircuito<EnvioPerdidoResultadoDTO>.Correcto(resultado);
                }
                if (!await escritura.ApuntarAparecidoAsync(id, que, usuario, peticion.Motivo).ConfigureAwait(false))
                {
                    return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, CodigosEnvioPerdido.PASO_NO_PERMITIDO,
                        $"El envío perdido {id} ha cambiado mientras tanto: vuelva a cargarlo.");
                }
                if (avisos != null)
                {
                    NotificacionPushDTO notificacion = AvisosEnviosPerdidos.Notificacion($"El envío perdido {id} ha aparecido entregado", texto, id, registro.Pedido);
                    await avisos.AvisarVendedorAsync(registro.Empresa, registro.Pedido, notificacion).ConfigureAwait(false);
                    await avisos.AvisarAdministracionAsync(notificacion).ConfigureAwait(false);
                }
                resultado.Mensaje = "Apuntado. " + texto;
            }
            else
            {
                // AntesDeReponer: la nota aún sin picking se borra, el coste se deshace y los recibos vuelven
                if (registro.NotaReposicion.HasValue)
                {
                    Dictionary<int, SituacionNotaReposicion> notas = await datos.NotasAsync(new[] { registro.NotaReposicion.Value }).ConfigureAwait(false);
                    if (notas != null && notas.TryGetValue(registro.NotaReposicion.Value, out SituacionNotaReposicion nota) && nota.EnMarcha)
                    {
                        return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, CodigosEnvioPerdido.NOTA_EN_MARCHA,
                            $"La nota {registro.NotaReposicion} ya tiene picking o ha salido: la reposición ya está en marcha. Si llega el original, el cliente tendrá dos: use «Entregado».");
                    }
                }
                List<LineaAReponer> lineas = await LineasDelRegistroAsync(registro).ConfigureAwait(false);
                Dictionary<string, string> cuentasVariacion = await datos.CuentasVariacionAsync(registro.Empresa, lineas.Select(l => l.Linea.Grupo)).ConfigureAwait(false);
                string cuenta = string.IsNullOrWhiteSpace(registro.CuentaCoste) ? ReglasEnvioPerdido.CuentaPorDefecto(registro.Agencia) : registro.CuentaCoste;
                if (peticion.Ensayo)
                {
                    resultado.Mensaje = $"Se borraría la nota {registro.NotaReposicion}" +
                        (registro.AsientoCoste.HasValue ? $", se desharía el coste del asiento {registro.AsientoCoste}" : string.Empty) +
                        (registro.EfectosRetenidos.Count > 0 && !registro.EfectosLiberados.HasValue ? " y se devolverían los recibos a su estado" : string.Empty) +
                        ". El envío perdido quedaría anulado.";
                    return ResultadoCircuito<EnvioPerdidoResultadoDTO>.Correcto(resultado);
                }
                if (registro.AsientoCoste.HasValue && !await datos.DiarioDisponibleAsync(registro.Empresa).ConfigureAwait(false))
                {
                    return SinScript<EnvioPerdidoResultadoDTO>();
                }
                int? contraasiento;
                try
                {
                    contraasiento = await escritura.AnularAntesDeReponerAsync(registro, nombreAgencia, lineas, cuenta, cuentasVariacion, usuario, peticion.Motivo, hoy()).ConfigureAwait(false);
                }
                catch (NestoBusinessException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
                {
                    return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, ex.Context?.ErrorCode, ex.Message);
                }
                resultado.Mensaje = $"Anulado: la nota {registro.NotaReposicion} está borrada" +
                    (contraasiento.HasValue ? $" y el coste deshecho en el asiento {contraasiento}" : string.Empty) + ".";
            }
            resultado.Registro = (await CompletarAsync(new List<EnvioPerdidoDTO> { await datos.Perdidos.LeerAsync(id).ConfigureAwait(false) }).ConfigureAwait(false)).First();
            return ResultadoCircuito<EnvioPerdidoResultadoDTO>.Correcto(resultado);
        }

        /// <summary>
        /// «Ha vuelto» (17/12/26): la caja entera vuelve al almacén. Entra el stock y se deshace el coste de sus líneas; la nota de reposición y
        /// el extracto del cliente no se tocan. Devuelve el error, o null si ha ido bien (el mensaje queda en <paramref name="resultado"/>).
        /// </summary>
        private async Task<ResultadoCircuito<EnvioPerdidoResultadoDTO>> HaVueltoAsync(EnvioPerdidoDTO registro, EnvioPerdidoAparecidoDTO peticion,
            string nombreAgencia, string usuario, EnvioPerdidoResultadoDTO resultado)
        {
            string errorLineas = ReglasEnvioPerdido.ErrorLineasHaVuelto(registro, peticion.Lineas);
            if (errorLineas != null)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Invalido, CodigosEnvioPerdido.LINEAS_INVALIDAS, errorLineas);
            }
            List<LineaAReponer> lineas = await LineasDelRegistroAsync(registro).ConfigureAwait(false);
            if (lineas.Count == 0)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, CodigosEnvioPerdido.SIN_LINEAS,
                    $"El envío perdido {registro.Envio} no tiene líneas guardadas: no se sabe qué meter en el almacén.");
            }
            // Antes del ensayo: si falta el script, que la pantalla no pida confirmar algo que no se va a poder hacer
            if (!await datos.DiarioProductosDisponibleAsync(registro.Empresa).ConfigureAwait(false)
                || (registro.AsientoCoste.HasValue && !await datos.DiarioDisponibleAsync(registro.Empresa).ConfigureAwait(false)))
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.SinScript, CodigosEnvioPerdido.SIN_SCRIPT, ReglasEnvioPerdido.MENSAJE_HA_VUELTO_SIN_SCRIPT);
            }
            int unidades = lineas.Sum(l => l.Cantidad);
            string textoUnidades = unidades == 1 ? "1 unidad" : $"{unidades} unidades";
            string almacenes = string.Join(", ", lineas.Select(l => l.Linea.Almacen?.Trim()).Where(a => !string.IsNullOrEmpty(a)).Distinct());
            if (peticion.Ensayo)
            {
                resultado.Mensaje = $"Entrarían {textoUnidades} en el almacén ({almacenes}), pendientes de ubicar si se ubican" +
                    (registro.AsientoCoste.HasValue ? $", y se desharía el coste del asiento {registro.AsientoCoste}" : string.Empty) +
                    (registro.NotaReposicion.HasValue ? $". La reposición (nota {registro.NotaReposicion}) sigue su curso." : ".");
                return null;
            }
            Dictionary<string, string> cuentasVariacion = await datos.CuentasVariacionAsync(registro.Empresa, lineas.Select(l => l.Linea.Grupo)).ConfigureAwait(false);
            string cuenta = string.IsNullOrWhiteSpace(registro.CuentaCoste) ? ReglasEnvioPerdido.CuentaPorDefecto(registro.Agencia) : registro.CuentaCoste;
            HaVueltoPerdidoHecho hecho;
            try
            {
                hecho = await escritura.HaVueltoAsync(registro, nombreAgencia, lineas, cuenta, cuentasVariacion, usuario, peticion.Motivo, hoy()).ConfigureAwait(false);
            }
            catch (NestoBusinessException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
            {
                return Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.Conflicto, ex.Context?.ErrorCode, ex.Message);
            }
            resultado.Mensaje = $"Apuntado: han entrado {textoUnidades} en el almacén ({almacenes}; traspaso {hecho.Traspaso})" +
                (hecho.PendientesDeUbicar > 0 ? ", pendientes de ubicar" : string.Empty) +
                (hecho.Contraasiento.HasValue ? $", y el coste se ha deshecho en el asiento {hecho.Contraasiento}" : string.Empty) +
                (registro.NotaReposicion.HasValue ? $". La reposición (nota {registro.NotaReposicion}) sigue su curso." : ".");
            return null;
        }

        /// <summary>Las líneas guardadas en la fila, con el coste que se apuntó (para deshacerlo igual) y el centro de coste de hoy.</summary>
        private async Task<List<LineaAReponer>> LineasDelRegistroAsync(EnvioPerdidoDTO registro)
        {
            List<LineaEnvioPerdidoLeida> detalle = await datos.DetalleLineasAsync(registro.Empresa, registro.Pedido, registro.Lineas.Select(l => l.NumeroOrden))
                .ConfigureAwait(false) ?? new List<LineaEnvioPerdidoLeida>();
            return registro.Lineas.Select(l =>
            {
                LineaEnvioPerdidoLeida d = detalle.FirstOrDefault(x => x.NumeroOrden == l.NumeroOrden) ?? new LineaEnvioPerdidoLeida { NumeroOrden = l.NumeroOrden };
                return new LineaAReponer
                {
                    Linea = new LineaEnvioPerdidoLeida
                    {
                        Empresa = registro.Empresa,
                        Pedido = registro.Pedido,
                        NumeroOrden = l.NumeroOrden,
                        Producto = l.Producto,
                        Grupo = l.Grupo,
                        Coste = l.CosteUnitario ?? 0m,
                        Cantidad = l.Cantidad,
                        CentroCoste = d.CentroCoste,
                        Almacen = d.Almacen,
                        Departamento = d.Departamento,
                        Delegacion = d.Delegacion,
                        FormaVenta = d.FormaVenta
                    },
                    Cantidad = l.Cantidad
                };
            }).ToList();
        }

        // ---------------------------------------------------------------- recibos y avisos fuera de la pantalla

        /// <summary>Devuelve los recibos de las reposiciones entregadas (o anuladas). Nunca lanza. Devuelve cuántas filas ha liberado.</summary>
        public async Task<int> LiberarPendientesAsync(string usuario)
        {
            int liberadas = 0;
            try
            {
                List<EnvioPerdidoDTO> filas = await datos.Perdidos.ConEfectosRetenidosAsync().ConfigureAwait(false) ?? new List<EnvioPerdidoDTO>();
                if (filas.Count == 0)
                {
                    return 0;
                }
                Dictionary<int, SituacionNotaReposicion> notas = await datos.NotasAsync(filas.Where(f => f.NotaReposicion.HasValue).Select(f => f.NotaReposicion.Value))
                    .ConfigureAwait(false) ?? new Dictionary<int, SituacionNotaReposicion>();
                foreach (EnvioPerdidoDTO f in filas)
                {
                    SituacionNotaReposicion nota = f.NotaReposicion.HasValue && notas.TryGetValue(f.NotaReposicion.Value, out SituacionNotaReposicion n) ? n : null;
                    if (ReglasEnvioPerdido.TocaLiberar(f, nota?.Existe ?? false, nota?.EstadoEnvio))
                    {
                        liberadas += await LiberarSinLanzarAsync(f, usuario, nota?.Existe == true ? "Reposición entregada" : "Reposición anulada").ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envío perdido] No se han podido repasar los recibos retenidos: {ex.Message}", ex));
            }
            return liberadas;
        }

        private async Task<int> LiberarSinLanzarAsync(EnvioPerdidoDTO f, string usuario, string motivo)
        {
            try
            {
                _ = await escritura.LiberarEfectosAsync(f, usuario, motivo).ConfigureAwait(false);
                return 1;
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envío perdido] No se han podido devolver los recibos del envío {f.Envio}: {ex.Message}", ex));
                return 0;
            }
        }

        /// <summary>
        /// Un envío ha pasado a entregado (seguimiento, «Dar por cerrado», PUT, repartidor). Si es el de una reposición, devuelve sus recibos; si
        /// es el que se dio por perdido, avisa a Administración (no anula nada). Nunca lanza.
        /// </summary>
        public async Task TrasEntregadoAsync(EnviosAgencia envio, string usuario)
        {
            try
            {
                if (envio == null || (envio.Estado != Constantes.Agencias.ESTADO_ENTREGADO && envio.Estado != Constantes.Agencias.ESTADO_CERRADO_A_MANO)
                    || !datos.Perdidos.TablaDisponible())
                {
                    return;
                }
                if (envio.Pedido.HasValue)
                {
                    EnvioPerdidoDTO deLaNota = await datos.Perdidos.LeerPorNotaAsync(envio.Empresa, envio.Pedido.Value).ConfigureAwait(false);
                    if (deLaNota != null && ReglasEnvioPerdido.TocaLiberar(deLaNota, true, Constantes.Agencias.ESTADO_ENTREGADO))
                    {
                        _ = await LiberarSinLanzarAsync(deLaNota, usuario, $"Reposición entregada (envío {envio.Numero})").ConfigureAwait(false);
                    }
                }
                EnvioPerdidoDTO perdido = await datos.Perdidos.LeerAsync(envio.Numero).ConfigureAwait(false);
                if (perdido == null || perdido.Estado == EstadosEnvioPerdido.ANULADA || !string.IsNullOrEmpty(perdido.Aparecido) || avisos == null)
                {
                    return;
                }
                SituacionNotaReposicion nota = null;
                if (perdido.NotaReposicion.HasValue)
                {
                    Dictionary<int, SituacionNotaReposicion> notas = await datos.NotasAsync(new[] { perdido.NotaReposicion.Value }).ConfigureAwait(false);
                    notas?.TryGetValue(perdido.NotaReposicion.Value, out nota);
                }
                string cuerpo = $"La agencia dice que ha entregado el envío {envio.Numero} (pedido {perdido.Pedido}), que se dio por perdido. " +
                    (nota != null && nota.Existe && !nota.EnMarcha
                        ? $"La reposición (nota {perdido.NotaReposicion}) todavía no ha salido: si no hace falta, anúlela con «Ha aparecido» › «Antes de reponer»."
                        : "La reposición ya está en marcha: el cliente puede tener la mercancía dos veces. Apúntelo con «Ha aparecido» › «Entregado».");
                await avisos.AvisarAdministracionAsync(AvisosEnviosPerdidos.Notificacion($"Ha aparecido el envío perdido {envio.Numero}", cuerpo, envio.Numero, perdido.Pedido))
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Envío perdido] Tras la entrega del envío {envio?.Numero}: {ex.Message}", ex));
            }
        }

        // ---------------------------------------------------------------- comunes

        private static ResultadoCircuito<T> Error<T>(TipoResultadoCircuito tipo, string codigo, string mensaje) where T : class
            => ResultadoCircuito<T>.Error(tipo, codigo, mensaje);

        private static ResultadoCircuito<T> SinScript<T>() where T : class
            => ResultadoCircuito<T>.Error(TipoResultadoCircuito.SinScript, CodigosEnvioPerdido.SIN_SCRIPT, MENSAJE_SIN_SCRIPT);

        private static ResultadoCircuito<EnvioPerdidoResultadoDTO> NoRegistrado(int id)
            => Error<EnvioPerdidoResultadoDTO>(TipoResultadoCircuito.NoEncontrado, CodigosEnvioPerdido.NO_REGISTRADO, $"El envío {id} no está dado por perdido.");

        // ---------------------------------------------------------------- permisos

        /// <summary>Los mismos que abonar un envío del circuito de devoluciones: Administración, Almacén, Dirección e Informática.</summary>
        public static bool PuedeGestionar(IPrincipal usuario) => PermisosDevueltos.PuedeAbonarEnvio(usuario);

        public const string MENSAJE_SIN_PERMISO = "Dar un envío por perdido o apuntar que ha aparecido solo lo pueden hacer Administración, " +
            "Almacén, Dirección e Informática.";
    }
}
