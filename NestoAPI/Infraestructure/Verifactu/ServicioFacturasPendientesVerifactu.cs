using NestoAPI.Models;
using NestoAPI.Models.Facturas;
using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Verifactu
{
    public interface IServicioFacturasPendientesVerifactu
    {
        /// <summary>Las facturas que Verifactu todavía no da por buenas, de la más antigua a la más reciente.</summary>
        Task<List<FacturaPendienteVerifactuDTO>> Listar();

        /// <summary>Como <see cref="Listar()"/>; con <paramref name="incluirNoDeclaradas"/>, también las apartadas con «No declarar».</summary>
        Task<List<FacturaPendienteVerifactuDTO>> Listar(bool incluirNoDeclaradas);

        /// <summary>
        /// 11/11/26 (CV2600692/693): aparta una factura sin registro, con error de envío y anterior a la entrada en vigor de
        /// Verifactu, para que no se reintente ni salga en la lista ni en el aviso. Null si no existe.
        /// </summary>
        Task<ResultadoReintentoVerifactuDTO> NoDeclarar(string empresa, string numeroFactura, string motivo, string usuario);

        /// <summary>Vuelve a enviar la factura a Verifactu (alta o subsanación, según esté). Null si no existe.</summary>
        Task<ResultadoReintentoVerifactuDTO> Reintentar(string empresa, string numeroFactura);

        /// <summary>
        /// NestoAPI#392: marca una factura completa cuyo NIF no se puede conseguir para declararla como
        /// simplificada (F2; sus rectificativas, R5). Null si no existe; Exitoso = false si no se puede
        /// (supera el límite legal, es rectificativa, ya está registrada...).
        /// </summary>
        Task<ResultadoReintentoVerifactuDTO> DeclararSimplificada(string empresa, string numeroFactura, string motivo, string usuario);

        /// <summary>
        /// CV2600877 (30/12/26): rellena los datos fiscales vacíos de una factura sin registro con los de la ficha principal del cliente y la
        /// manda a Verifactu. Con <paramref name="ensayo"/>, solo dice qué cambiaría. Null si no existe; Exitoso y DatosCompletados = false
        /// si no se puede.
        /// </summary>
        Task<ResultadoReintentoVerifactuDTO> CompletarDatosFiscales(string empresa, string numeroFactura, bool ensayo, string usuario);
    }

    /// <summary>
    /// NestoAPI#522: lo que ve y hace administración en la ventana de facturas pendientes de Verifactu de Nesto.
    /// Salen las facturas de las series que tramitan, desde el arranque de la declaración (la misma guarda que
    /// el job: nunca el histórico), que:
    /// - no tienen registro (sin UUID): pendientes de enviar, rechazadas por Verifacti antes de llegar a la AEAT,
    ///   pendientes por incidencia técnica o sin datos fiscales; o
    /// - tienen registro pero la AEAT lo ha dado por incorrecto o rechazado (el job guarda el motivo).
    /// El motivo es VerifactuUltimoError (el último error del envío o el veredicto de la AEAT).
    /// «Reintentar» hace lo mismo que el job (alta, o subsanación si es antigua) y, para las incorrectas en la
    /// AEAT, la subsanación con rechazo_previo = X.
    /// </summary>
    public class ServicioFacturasPendientesVerifactu : IServicioFacturasPendientesVerifactu
    {
        internal const string SITUACION_PENDIENTE = "Pendiente de enviar";
        internal const string SITUACION_RECHAZADA_VERIFACTI = "Rechazada al enviarla";
        internal const string SITUACION_INCIDENCIA = "Pendiente por incidencia técnica";
        internal const string SITUACION_INCIDENCIA_ANTIGUA = "Incidencia técnica de hace más de un día";
        internal const string SITUACION_SIN_DATOS_FISCALES = "Sin datos fiscales";
        internal const string SITUACION_INCORRECTA_AEAT = "Incorrecta en la AEAT";
        internal const string SITUACION_NO_DECLARADA = "No declarada (apartada)";

        /// <summary>
        /// Entrada en vigor de Verifactu para las sociedades (RDL 15/2025). Antes, una factura que no se puede declarar se puede
        /// apartar con «No declarar»; desde ese día todas tienen que declararse.
        /// </summary>
        public static readonly DateTime FECHA_ENTRADA_EN_VIGOR_VERIFACTU = new DateTime(2027, 1, 1);
        internal const int LONGITUD_MINIMA_MOTIVO_NO_DECLARAR = 10;

        private const int MAXIMO_FACTURAS = 500;

        private readonly NVEntities db;
        private readonly Func<CabFacturaVta, Task<VerifactuResponse>> reenviar;
        private readonly Func<CabFacturaVta, Task<VerifactuResponse>> subsanar;
        private readonly Func<DateTime> hoy;

        /// <summary>La escritura todo o nada (con el contexto falso de los tests no hay transacción que abrir).</summary>
        internal Func<string, Func<Task>, Task> TodoONada { get; set; }

        public ServicioFacturasPendientesVerifactu() : this(null)
        {
        }

        internal ServicioFacturasPendientesVerifactu(NVEntities db,
            Func<CabFacturaVta, Task<VerifactuResponse>> reenviar = null,
            Func<CabFacturaVta, Task<VerifactuResponse>> subsanar = null,
            Func<DateTime> hoy = null)
        {
            this.db = db ?? new NVEntities();
            this.reenviar = reenviar ?? ReenviarConServicioFacturas;
            this.subsanar = subsanar ?? SubsanarConServicioFacturas;
            this.hoy = hoy ?? (() => DateTime.Today);
            TodoONada = (operacion, cuerpo) => UnidadDeTrabajo.TodoONadaAsync(this.db, operacion, u => cuerpo());
        }

        public Task<List<FacturaPendienteVerifactuDTO>> Listar() => Listar(false);

        public async Task<List<FacturaPendienteVerifactuDTO>> Listar(bool incluirNoDeclaradas)
        {
            List<string> series = RegistroSeriesVerifactu.CodigosQueTramitan;
            DateTime fechaInicio = VerifactuJobsService.FechaInicioDeclaracion;
            List<CabFacturaVta> facturas = await db.CabsFacturasVtas
                .Where(f => f.Fecha >= fechaInicio && series.Contains(f.Serie)
                    && (incluirNoDeclaradas || f.VerifactuEstado == null || f.VerifactuEstado != VerifactuJobsService.ESTADO_DESCARTADA)
                    && (f.VerifactuUUID == null || f.VerifactuUUID == ""
                        || (f.VerifactuEstado != null
                            && (f.VerifactuEstado.Contains("Incorrecto") || f.VerifactuEstado.Contains("Rechaz")))))
                .OrderBy(f => f.Fecha).ThenBy(f => f.Número)
                .Take(MAXIMO_FACTURAS)
                .ToListAsync().ConfigureAwait(false);

            // Las que no tienen datos fiscales persistidos (camino viejo #348) no traen nombre: se busca en la ficha.
            List<string> clientesSinNombre = facturas
                .Where(f => string.IsNullOrWhiteSpace(f.NombreFiscal))
                .Select(f => f.Nº_Cliente)
                .Distinct()
                .ToList();
            List<Cliente> fichas = clientesSinNombre.Any()
                ? await db.Clientes.Where(c => clientesSinNombre.Contains(c.Nº_Cliente)).ToListAsync().ConfigureAwait(false)
                : new List<Cliente>();

            return facturas
                .Where(f => !EstaRegistrada(f)) // la consulta usa LIKE; aquí se aplica la misma regla que el job
                .Select(f => Mapear(f, fichas))
                .ToList();
        }

        public async Task<ResultadoReintentoVerifactuDTO> Reintentar(string empresa, string numeroFactura)
        {
            string numero = numeroFactura?.Trim();
            string codigoEmpresa = empresa?.Trim();
            CabFacturaVta factura = await db.CabsFacturasVtas
                .FirstOrDefaultAsync(f => f.Empresa == codigoEmpresa && f.Número == numero).ConfigureAwait(false);
            if (factura == null)
            {
                return null;
            }
            if (!RegistroSeriesVerifactu.TramitaVerifactu(factura.Serie))
            {
                return new ResultadoReintentoVerifactuDTO
                {
                    Exitoso = false,
                    Mensaje = $"La factura {numero} es de la serie {factura.Serie?.Trim()}, que no se declara a Verifactu."
                };
            }
            if (EstaRegistrada(factura))
            {
                return new ResultadoReintentoVerifactuDTO
                {
                    Exitoso = true,
                    Mensaje = $"La factura {numero} ya está registrada en Verifactu (estado {factura.VerifactuEstado?.Trim()}). No hay nada que reenviar."
                };
            }

            FacturaPendienteVerifactuDTO antes = Mapear(factura, null);
            if (!antes.PuedeReintentar)
            {
                return new ResultadoReintentoVerifactuDTO { Exitoso = false, Mensaje = antes.QueHacer, Factura = antes };
            }

            // 11/11/26: reintentar una apartada con «No declarar» la vuelve a abrir (alguien ha corregido el dato).
            if (EstaNoDeclarada(factura))
            {
                factura.VerifactuEstado = null;
                _ = db.Modificaciones.Add(new Modificacion
                {
                    Tabla = "CabFacturaVta",
                    Anterior = $"Factura {numero} VerifactuEstado={VerifactuJobsService.ESTADO_DESCARTADA} VerifactuUltimoError={factura.VerifactuUltimoError?.Trim()}",
                    Nuevo = "Se vuelve a abrir para declararla a Verifactu (Reintentar sobre una factura apartada con «No declarar»).",
                    Usuario = "NestoAPI"
                });
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
            }

            bool esIncorrectaEnLaAeat = TieneRegistro(factura);
            VerifactuResponse respuesta = esIncorrectaEnLaAeat
                ? await subsanar(factura).ConfigureAwait(false)
                : await reenviar(factura).ConfigureAwait(false);

            var resultado = new ResultadoReintentoVerifactuDTO();
            if (respuesta != null && respuesta.Exitoso)
            {
                resultado.Exitoso = true;
                resultado.Mensaje = $"La factura {numero} se ha enviado a Verifactu" +
                    (esIncorrectaEnLaAeat ? " como subsanación" : string.Empty) +
                    ". La AEAT la confirma en unos minutos; si la volviera a rechazar, saldrá otra vez en esta lista con el motivo." +
                    // NestoAPI#522 (parte 1): la definitiva la manda el job en su siguiente pasada
                    (factura.VerifactuEnviadaProvisional == true
                        ? " El cliente recibió por correo el justificante provisional: la factura definitiva se le mandará sola en menos de una hora."
                        : string.Empty);
            }
            else if (respuesta != null)
            {
                resultado.Exitoso = false;
                resultado.Mensaje = $"Verifactu no ha aceptado la factura {numero}: " +
                    $"{respuesta.CodigoError} {respuesta.MensajeError}".Trim();
            }
            else
            {
                resultado.Exitoso = false;
                resultado.Mensaje = $"No se ha podido enviar la factura {numero}. " +
                    (string.IsNullOrWhiteSpace(factura.VerifactuUltimoError)
                        ? "El motivo ha quedado registrado en ELMAH."
                        : "Motivo: " + factura.VerifactuUltimoError.Trim());
            }
            // Tal y como queda (el envío actualiza la misma entidad): null si ya no está pendiente.
            resultado.Factura = EstaRegistrada(factura) ? null : Mapear(factura, null);
            return resultado;
        }

        /// <summary>Con registro en Verifactu (UUID).</summary>
        private static bool TieneRegistro(CabFacturaVta factura)
        {
            return !string.IsNullOrWhiteSpace(factura.VerifactuUUID);
        }

        /// <summary>Registrada y sin rechazo de la AEAT: no tiene nada que hacer aquí.</summary>
        internal static bool EstaRegistrada(CabFacturaVta factura)
        {
            return TieneRegistro(factura) && !VerifactuJobsService.EsEstadoDeRechazo(factura.VerifactuEstado);
        }

        internal FacturaPendienteVerifactuDTO Mapear(CabFacturaVta factura, List<Cliente> fichas)
        {
            string nombre = factura.NombreFiscal?.Trim();
            if (string.IsNullOrWhiteSpace(nombre) && fichas != null)
            {
                nombre = fichas.FirstOrDefault(c => c.Empresa?.Trim() == factura.Empresa?.Trim()
                        && c.Nº_Cliente?.Trim() == factura.Nº_Cliente?.Trim()
                        && c.Contacto?.Trim() == factura.Contacto?.Trim())?.Nombre?.Trim();
            }
            string situacion = Situacion(factura, hoy());
            return new FacturaPendienteVerifactuDTO
            {
                Empresa = factura.Empresa?.Trim(),
                Numero = factura.Número?.Trim(),
                Serie = factura.Serie?.Trim(),
                Fecha = factura.Fecha,
                Cliente = factura.Nº_Cliente?.Trim(),
                Contacto = factura.Contacto?.Trim(),
                Nombre = nombre,
                Situacion = situacion,
                Estado = factura.VerifactuEstado?.Trim(),
                Motivo = factura.VerifactuUltimoError?.Trim(),
                QueHacer = QueHacer(situacion),
                UltimoIntento = factura.VerifactuUltimoIntento,
                PuedeReintentar = situacion != SITUACION_SIN_DATOS_FISCALES && situacion != SITUACION_INCIDENCIA_ANTIGUA,
                NoDeclarada = EstaNoDeclarada(factura),
                PuedeNoDeclararse = MotivoParaNoPoderApartar(factura, new string('x', LONGITUD_MINIMA_MOTIVO_NO_DECLARAR), hoy()) == null,
                // NestoAPI#392
                DeclararSimplificada = factura.VerifactuDeclararSimplificada == true,
                PuedeDeclararSimplificada = TieneProblemaDeNif(factura) && MotivoParaNoDeclararSimplificada(factura, "-") == null
            };
        }

        /// <summary>
        /// La situación de una factura no registrada (o incorrecta en la AEAT), en palabras de administración.
        /// El orden importa: el rechazo de la AEAT y la exclusión por datos fiscales mandan sobre la incidencia.
        /// </summary>
        internal static string Situacion(CabFacturaVta factura, DateTime hoy)
        {
            if (TieneRegistro(factura))
            {
                return SITUACION_INCORRECTA_AEAT;
            }
            if (EstaNoDeclarada(factura))
            {
                return SITUACION_NO_DECLARADA;
            }
            if (factura.VerifactuEstado?.Trim() == VerifactuJobsService.ESTADO_SIN_DATOS_FISCALES)
            {
                return SITUACION_SIN_DATOS_FISCALES;
            }
            if (factura.VerifactuIncidencia == true)
            {
                // Verifacti solo admite el create con incidencia hasta el día siguiente a la fecha (28/09/26)
                return factura.Fecha.Date < hoy.Date.AddDays(-1) ? SITUACION_INCIDENCIA_ANTIGUA : SITUACION_INCIDENCIA;
            }
            return string.IsNullOrWhiteSpace(factura.VerifactuUltimoError) ? SITUACION_PENDIENTE : SITUACION_RECHAZADA_VERIFACTI;
        }

        internal static string QueHacer(string situacion)
        {
            switch (situacion)
            {
                case SITUACION_INCORRECTA_AEAT:
                    return "Corregid lo que dice el motivo (NIF o nombre del cliente: ventana «NIF incorrectos») y pulsad Reintentar: se enviará como subsanación, con el mismo número y la misma fecha.";
                case SITUACION_RECHAZADA_VERIFACTI:
                    return "Corregid lo que dice el motivo (NIF o nombre del cliente: ventana «NIF incorrectos») y pulsad Reintentar. Si no, se reintenta sola cada hora.";
                case SITUACION_INCIDENCIA:
                    return "Verifactu no respondía cuando se emitió. Se reenvía sola cada hora con la marca de incidencia; podéis pulsar Reintentar para no esperar.";
                case SITUACION_INCIDENCIA_ANTIGUA:
                    return "Verifactu no respondía y ya ha pasado más de un día: Verifacti no admite reenviarla. Avisad a Carlos para revisarla a mano.";
                case SITUACION_NO_DECLARADA:
                    return "Apartada con «No declarar»: ni se reintenta ni avisa. Si se corrige el dato, pulsad Reintentar y se volverá a declarar.";
                case SITUACION_SIN_DATOS_FISCALES:
                    return "La factura se creó sin el nombre o el NIF del cliente, o con un NIF que no vale, y no se puede declarar. Ponedlos bien en la ficha principal del cliente y avisad a Informática para completar los datos de la factura.";
                default:
                    return "Todavía no se ha enviado. Se envía sola cada hora; podéis pulsar Reintentar para no esperar.";
            }
        }

        /// <summary>
        /// NestoAPI#392: salida legal para una factura COMPLETA emitida con un NIF que no se puede conseguir
        /// (caso 9093, NIF de relleno). No se puede dejar sin declarar (huecos en la serie y en el encadenamiento),
        /// así que se declara como SIMPLIFICADA: F2 sin destinatario, y sus rectificativas como R5. Solo si el
        /// importe cabe en una simplificada (400 €, art. 4 RD 1619/2012, #325); por encima no hay salida sin el NIF.
        /// Deja la factura (y sus rectificativas) lista para enviar: la manda el job en su siguiente pasada o el
        /// botón «Reintentar». El motivo queda auditado en Modificaciones (la tabla de auditoría de los cambios en
        /// datos fiscales de CabFacturaVta, #330), con quién lo hizo y el error que tenía la factura.
        /// </summary>
        public async Task<ResultadoReintentoVerifactuDTO> DeclararSimplificada(string empresa, string numeroFactura, string motivo, string usuario)
        {
            string numero = numeroFactura?.Trim();
            string codigoEmpresa = empresa?.Trim();
            string motivoLimpio = motivo?.Trim();
            CabFacturaVta factura = await db.CabsFacturasVtas
                .Include(f => f.LinPedidoVtas)
                .FirstOrDefaultAsync(f => f.Empresa == codigoEmpresa && f.Número == numero).ConfigureAwait(false);
            if (factura == null)
            {
                return null;
            }

            string noSePuede = MotivoParaNoDeclararSimplificada(factura, motivoLimpio);
            if (noSePuede != null)
            {
                return new ResultadoReintentoVerifactuDTO { Exitoso = false, Mensaje = noSePuede, Factura = Mapear(factura, null) };
            }

            // El mismo importe que se declararía (y que vigila el aviso de #325 en ServicioFacturas)
            decimal importe = Math.Abs(MapeadorFacturaVerifactu.Mapear(factura).ImporteTotal);
            if (importe > MapeadorFacturaVerifactu.LIMITE_FACTURA_SIMPLIFICADA)
            {
                return new ResultadoReintentoVerifactuDTO
                {
                    Exitoso = false,
                    Mensaje = $"La factura {numero} es de {importe:C} y una factura simplificada no puede pasar de " +
                        $"{MapeadorFacturaVerifactu.LIMITE_FACTURA_SIMPLIFICADA:C} (art. 4 RD 1619/2012). " +
                        "No hay salida sin el NIF: hay que conseguir el NIF real del cliente y corregirlo en la ventana «NIF incorrectos».",
                    Factura = Mapear(factura, null)
                };
            }

            string antes = $"Factura {numero} CifNif={factura.CifNif?.Trim()} NombreFiscal={factura.NombreFiscal?.Trim()} " +
                $"VerifactuEstado={factura.VerifactuEstado?.Trim()} VerifactuUltimoError={factura.VerifactuUltimoError?.Trim()}";
            MarcarParaDeclararSimplificada(factura);

            // Las rectificativas ya emitidas heredan la marca y salen también de la exclusión (se declaran R5).
            // Las que se emitan después la heredan al enviarlas (ServicioFacturas.CargarFacturasRectificadas).
            List<string> numerosRectificativas = await db.LinFacturaVtaRectificaciones
                .Where(r => r.Empresa == codigoEmpresa && r.FacturaOriginalNumero.Trim() == numero)
                .Select(r => r.NumeroFactura)
                .Distinct()
                .ToListAsync().ConfigureAwait(false);
            var heredan = new List<string>();
            foreach (string numeroRectificativa in numerosRectificativas
                .Select(n => n?.Trim()).Where(n => !string.IsNullOrEmpty(n)).Distinct())
            {
                CabFacturaVta rectificativa = await db.CabsFacturasVtas
                    .FirstOrDefaultAsync(f => f.Empresa == codigoEmpresa && f.Número.Trim() == numeroRectificativa).ConfigureAwait(false);
                if (rectificativa == null || EstaRegistrada(rectificativa))
                {
                    continue;
                }
                MarcarParaDeclararSimplificada(rectificativa);
                heredan.Add(numeroRectificativa);
            }

            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            // Modificaciones.Usuario es Computed en el EDMX (lo rellena suser_sname()): el usuario real va en el texto.
            _ = db.Modificaciones.Add(new Modificacion
            {
                Tabla = "CabFacturaVta",
                Anterior = antes,
                Nuevo = "Se declara a Verifactu como SIMPLIFICADA (F2, sin destinatario) por NIF inconseguible (#392). " +
                    $"Usuario: {usuarioAuditoria}. Motivo: {motivoLimpio}" +
                    (heredan.Any() ? $". Rectificativas que heredan la marca (R5): {string.Join(", ", heredan)}" : string.Empty),
                Usuario = usuarioAuditoria
            });
            _ = await db.SaveChangesAsync().ConfigureAwait(false);

            return new ResultadoReintentoVerifactuDTO
            {
                Exitoso = true,
                Mensaje = $"La factura {numero} se declarará como simplificada (F2, sin destinatario)" +
                    (heredan.Any() ? $" y su rectificativa {string.Join(", ", heredan)} como R5" : string.Empty) +
                    ". Se envía sola en menos de una hora; podéis pulsar Reintentar para no esperar.",
                Factura = Mapear(factura, null)
            };
        }

        /// <summary>
        /// CV2600877 (cliente 17159; Carlos 30/12/26): la factura se creó cuando la ficha principal no tenía nombre, así que no se puede
        /// declarar («SinDatosFiscales»: ni el job ni «Reintentar» la tocan). Con el nombre ya en la ficha, esto rellena en la factura los
        /// datos fiscales VACÍOS (nunca pisa uno guardado), la saca de la exclusión y la manda por el mismo camino que «Reintentar».
        /// La ficha tiene que cumplir lo mismo que para facturar (<see cref="Facturas.ReglaDatosFiscalesParaFacturar"/>).
        /// </summary>
        public async Task<ResultadoReintentoVerifactuDTO> CompletarDatosFiscales(string empresa, string numeroFactura, bool ensayo, string usuario)
        {
            string numero = numeroFactura?.Trim();
            string codigoEmpresa = empresa?.Trim();
            CabFacturaVta factura = await db.CabsFacturasVtas
                .FirstOrDefaultAsync(f => f.Empresa == codigoEmpresa && f.Número == numero).ConfigureAwait(false);
            if (factura == null)
            {
                return null;
            }
            if (TieneRegistro(factura))
            {
                return NoSeCompleta(factura, ensayo, $"La factura {numero} ya tiene registro en Verifactu (estado {factura.VerifactuEstado?.Trim()}): " +
                    "sus datos fiscales no se cambian.");
            }
            if (!Facturas.DatosFiscalesFactura.LeFaltan(factura))
            {
                return NoSeCompleta(factura, ensayo, $"A la factura {numero} no le falta ni el nombre ni el NIF: no hay nada que completar.");
            }

            List<Cliente> principales = await Facturas.DatosFiscalesFactura.LeerPrincipales(db, factura.Nº_Cliente).ConfigureAwait(false);
            string motivoFicha = MotivoFichaNoVale(factura, principales);
            if (motivoFicha != null)
            {
                return NoSeCompleta(factura, ensayo, motivoFicha);
            }
            Facturas.DatosFiscalesFactura datos = Facturas.DatosFiscalesFactura.DeLaFicha(db, principales.Single());
            List<CambioDatoFiscalDTO> cambios = datos.QueCompletaria(factura);
            if (!cambios.Any(c => c.Campo == nameof(CabFacturaVta.NombreFiscal) || c.Campo == nameof(CabFacturaVta.CifNif)))
            {
                return NoSeCompleta(factura, ensayo, $"Lo que le falta a la factura {numero} tampoco está en la ficha principal del cliente " +
                    $"{factura.Nº_Cliente?.Trim()}: escríbalo en la ficha y vuelva a intentarlo.");
            }
            if (ensayo)
            {
                return new ResultadoReintentoVerifactuDTO
                {
                    Exitoso = true,
                    Ensayo = true,
                    Mensaje = $"Ensayo: se completarían los datos de la factura {numero} y se enviaría a Verifactu. No se ha hecho nada.",
                    Cambios = cambios,
                    Factura = Mapear(factura, null)
                };
            }

            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            await TodoONada($"Completar los datos fiscales de la factura {numero}", async () =>
            {
                // Modificaciones.Usuario es Computed en el EDMX (lo rellena suser_sname()): el usuario real va en el texto.
                _ = db.Modificaciones.Add(new Modificacion
                {
                    Tabla = "CabFacturaVta",
                    Anterior = $"Factura {numero} {string.Join(" ", cambios.Select(c => $"{c.Campo}={c.Antes}"))} " +
                        $"VerifactuEstado={factura.VerifactuEstado?.Trim()} VerifactuUltimoError={factura.VerifactuUltimoError?.Trim()}",
                    Nuevo = $"Datos fiscales completados con la ficha principal del cliente {factura.Nº_Cliente?.Trim()}: " +
                        $"{string.Join(" ", cambios.Select(c => $"{c.Campo}={c.Despues}"))}. Usuario: {usuarioAuditoria}",
                    Usuario = usuarioAuditoria
                });
                datos.CompletarEn(factura);
                factura.VerifactuEstado = null;
                factura.VerifactuUltimoError = null;
                _ = await db.SaveChangesAsync().ConfigureAwait(false);
            }).ConfigureAwait(false);

            // Ya confirmado: si Verifactu no responde, los datos quedan puestos y la manda el job
            ResultadoReintentoVerifactuDTO resultado = await Reintentar(codigoEmpresa, numero).ConfigureAwait(false);
            resultado.DatosCompletados = true;
            resultado.Cambios = cambios;
            resultado.Mensaje = $"Datos fiscales de la factura {numero} completados. {resultado.Mensaje}";
            return resultado;
        }

        private ResultadoReintentoVerifactuDTO NoSeCompleta(CabFacturaVta factura, bool ensayo, string motivo)
            => new ResultadoReintentoVerifactuDTO { Exitoso = false, Ensayo = ensayo, Mensaje = motivo, Factura = Mapear(factura, null) };

        /// <summary>Lo mismo que se le exige a la ficha para facturar, dicho para completar (null si vale).</summary>
        private static string MotivoFichaNoVale(CabFacturaVta factura, List<Cliente> principales)
        {
            // El NIF solo se exige si a la factura le falta y es de las que tienen que llevarlo
            bool exigeNif = string.IsNullOrWhiteSpace(factura.CifNif) && Facturas.ReglaDatosFiscalesParaFacturar.ExigeNif(
                factura.Empresa, factura.IVA, RegistroSeriesVerifactu.EsSerieRectificativa(factura.Serie));
            Facturas.DecisionDatosFiscalesFactura decision = Facturas.ReglaDatosFiscalesParaFacturar.Decidir(factura.Nº_Cliente?.Trim(),
                principales.Select(c => new Facturas.FichaFiscalPrincipal { Contacto = c.Contacto, Nombre = c.Nombre, Nif = c.CIF_NIF }), exigeNif);
            if (decision.SePuedeFacturar)
            {
                return null;
            }
            if (decision.Codigo != Facturas.ReglaDatosFiscalesParaFacturar.CODIGO)
            {
                return decision.Motivo;
            }
            Cliente ficha = principales.Single();
            bool sinNombre = Clientes.NombreFiscalPlaceholder.NoEsNombreFiscalValido(ficha.Nombre);
            string falta = !sinNombre ? "NIF" : string.IsNullOrWhiteSpace(ficha.CIF_NIF) && exigeNif ? "nombre fiscal ni NIF" : "nombre fiscal";
            return $"La ficha principal del cliente {factura.Nº_Cliente?.Trim()} (contacto {ficha.Contacto?.Trim()}) no tiene {falta}: " +
                $"escríbalo en la ficha del cliente y vuelva a completar los datos de la factura {factura.Número?.Trim()}.";
        }

        /// <summary>
        /// 11/11/26 (CV2600692/693, cursos de 500 € que la AEAT rechaza por NIF/nombre y no caben en una simplificada): aparta la
        /// factura con el estado <see cref="VerifactuJobsService.ESTADO_DESCARTADA"/> (el de #551: el job, la lista y el aviso ya no
        /// la miran). Sin cambiar el esquema. Rastro en Modificaciones y ELMAH. Se deshace con «Reintentar».
        /// </summary>
        public async Task<ResultadoReintentoVerifactuDTO> NoDeclarar(string empresa, string numeroFactura, string motivo, string usuario)
        {
            string numero = numeroFactura?.Trim();
            string codigoEmpresa = empresa?.Trim();
            string motivoLimpio = motivo?.Trim();
            CabFacturaVta factura = await db.CabsFacturasVtas
                .FirstOrDefaultAsync(f => f.Empresa == codigoEmpresa && f.Número == numero).ConfigureAwait(false);
            if (factura == null)
            {
                return null;
            }
            string noSePuede = MotivoParaNoPoderApartar(factura, motivoLimpio, hoy());
            if (noSePuede != null)
            {
                return new ResultadoReintentoVerifactuDTO { Exitoso = false, Mensaje = noSePuede, Factura = Mapear(factura, null) };
            }

            string usuarioAuditoria = UsuarioAuditoriaHelper.ParaAuditoria(usuario);
            string antes = $"Factura {numero} VerifactuEstado={factura.VerifactuEstado?.Trim()} VerifactuUltimoError={factura.VerifactuUltimoError?.Trim()}";
            factura.VerifactuEstado = VerifactuJobsService.ESTADO_DESCARTADA;
            _ = db.Modificaciones.Add(new Modificacion
            {
                Tabla = "CabFacturaVta",
                Anterior = antes,
                Nuevo = $"No se declara a Verifactu (periodo previo a la entrada en vigor, {FECHA_ENTRADA_EN_VIGOR_VERIFACTU:dd/MM/yyyy}). " +
                    $"Usuario: {usuarioAuditoria}. Motivo: {motivoLimpio}",
                Usuario = usuarioAuditoria
            });
            _ = await db.SaveChangesAsync().ConfigureAwait(false);
            ElmahHelper.Log(new Exception($"[Verifactu] Factura {numero} apartada con «No declarar» por {usuarioAuditoria}: {motivoLimpio}"),
                "Sistema (Verifactu)");

            return new ResultadoReintentoVerifactuDTO
            {
                Exitoso = true,
                Mensaje = $"La factura {numero} no se declarará a Verifactu: ya no se reintenta ni sale en la lista. " +
                    "Si se corrige el dato, se puede volver a declarar con Reintentar (lista con las no declaradas).",
                Factura = null // ya no está pendiente: sale de la lista
            };
        }

        /// <summary>Apartada con «No declarar» (o descartada a mano, #551).</summary>
        internal static bool EstaNoDeclarada(CabFacturaVta factura) =>
            factura?.VerifactuEstado?.Trim() == VerifactuJobsService.ESTADO_DESCARTADA;

        /// <summary>Por qué no se puede apartar con «No declarar» (null si se puede).</summary>
        internal static string MotivoParaNoPoderApartar(CabFacturaVta factura, string motivo, DateTime hoy)
        {
            string numero = factura.Número?.Trim();
            string fechaVigor = FECHA_ENTRADA_EN_VIGOR_VERIFACTU.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
            if (hoy.Date >= FECHA_ENTRADA_EN_VIGOR_VERIFACTU)
            {
                return $"Desde el {fechaVigor} todas las facturas tienen que declararse.";
            }
            if (factura.Fecha.Date >= FECHA_ENTRADA_EN_VIGOR_VERIFACTU)
            {
                return $"La factura {numero} es del {factura.Fecha.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture)}: desde el {fechaVigor} todas las facturas tienen que declararse.";
            }
            if (string.IsNullOrWhiteSpace(motivo) || motivo.Trim().Length < LONGITUD_MINIMA_MOTIVO_NO_DECLARAR)
            {
                return $"Hay que indicar el motivo por el que no se declara (al menos {LONGITUD_MINIMA_MOTIVO_NO_DECLARAR} caracteres; queda registrado).";
            }
            if (!RegistroSeriesVerifactu.TramitaVerifactu(factura.Serie))
            {
                return $"La factura {numero} es de la serie {factura.Serie?.Trim()}, que no se declara a Verifactu.";
            }
            if (EstaNoDeclarada(factura))
            {
                return $"La factura {numero} ya está apartada: no se declara.";
            }
            if (TieneRegistro(factura))
            {
                return $"La factura {numero} ya tiene registro en Verifactu (estado {factura.VerifactuEstado?.Trim()}): no se puede dejar sin declarar.";
            }
            if (string.IsNullOrWhiteSpace(factura.VerifactuUltimoError))
            {
                return $"La factura {numero} no tiene ningún error de envío: se declara sola.";
            }
            return null;
        }

        /// <summary>NestoAPI#392: por qué no se puede declarar como simplificada (null si se puede).</summary>
        internal static string MotivoParaNoDeclararSimplificada(CabFacturaVta factura, string motivo)
        {
            string numero = factura.Número?.Trim();
            if (string.IsNullOrWhiteSpace(motivo))
            {
                return "Hay que indicar el motivo por el que se declara como simplificada (queda registrado).";
            }
            if (!RegistroSeriesVerifactu.TramitaVerifactu(factura.Serie))
            {
                return $"La factura {numero} es de la serie {factura.Serie?.Trim()}, que no se declara a Verifactu.";
            }
            if (RegistroSeriesVerifactu.EsSerieRectificativa(factura.Serie))
            {
                return $"La factura {numero} es una rectificativa: hay que marcar la factura que rectifica; " +
                    "la rectificativa hereda la marca y se declara como R5.";
            }
            if (MapeadorFacturaVerifactu.EsFacturaSimplificada(factura) || factura.VerifactuDeclararSimplificada == true)
            {
                return $"La factura {numero} ya se declara como simplificada.";
            }
            if (EstaRegistrada(factura))
            {
                return $"La factura {numero} ya está registrada en Verifactu (estado {factura.VerifactuEstado?.Trim()}): " +
                    "ya no se puede cambiar su tipo.";
            }
            return null;
        }

        /// <summary>
        /// NestoAPI#392: pone la marca y la saca de la exclusión del job (el NIF sin formato válido la dejaba
        /// como «sin datos fiscales», #391): como F2/R5 no lleva destinatario, ya se puede declarar.
        /// </summary>
        private static void MarcarParaDeclararSimplificada(CabFacturaVta factura)
        {
            factura.VerifactuDeclararSimplificada = true;
            if (TieneRegistro(factura))
            {
                return; // incorrecta en la AEAT: «Reintentar» la manda como subsanación, ya como simplificada
            }
            if (factura.VerifactuEstado?.Trim() == VerifactuJobsService.ESTADO_SIN_DATOS_FISCALES)
            {
                factura.VerifactuEstado = null;
            }
            factura.VerifactuUltimoError = null; // el error del NIF ya no aplica (queda en Modificaciones)
        }

        /// <summary>
        /// NestoAPI#392: ¿el problema de la factura es el NIF del destinatario? Solo entonces tiene sentido
        /// ofrecer «Declarar como simplificada»: NIF sin formato válido (#391, excluida del job) o rechazo por
        /// NIF de Verifacti o de la AEAT (con cualquier redacción: «no se encuentra registrado», «no está
        /// identificado», «formato»...). Es solo para enseñar el botón: el endpoint valida el resto.
        /// </summary>
        internal static bool TieneProblemaDeNif(CabFacturaVta factura)
        {
            string error = factura.VerifactuUltimoError;
            return error != null && error.IndexOf("NIF", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private async Task<VerifactuResponse> ReenviarConServicioFacturas(CabFacturaVta factura)
        {
            var servicioFacturas = new Facturas.ServicioFacturas(db);
            return RegistroSeriesVerifactu.EsSerieRectificativa(factura.Serie)
                ? await servicioFacturas.EnviarRectificativaAVerifactu(factura.Empresa, factura.Número).ConfigureAwait(false)
                : await servicioFacturas.EnviarFacturaAVerifactu(factura.Empresa, factura.Número).ConfigureAwait(false);
        }

        private async Task<VerifactuResponse> SubsanarConServicioFacturas(CabFacturaVta factura)
        {
            return await new Facturas.ServicioFacturas(db)
                .SubsanarFacturaRechazadaEnVerifactu(factura.Empresa, factura.Número).ConfigureAwait(false);
        }
    }
}
