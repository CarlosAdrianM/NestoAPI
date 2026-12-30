using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.CanalesExternos.Amazon.StockAmazon
{
    /// <summary>Lo que ha hecho una pasada de la subida: va al correo de Enrique, a ELMAH y (fila a fila) a dbo.AmazonStockSubidas.</summary>
    public class InformeSubidaStockAmazon
    {
        public string Pasada { get; set; }
        public DateTime Fecha { get; set; }
        /// <summary>true = no se ha cambiado nada en Amazon.</summary>
        public bool EsEnsayo { get; set; }
        public int SkusEnLista { get; set; }
        /// <summary>Con texto: no se ha subido nada, o la pasada se ha parado a medias, y por qué.</summary>
        public string MotivoGeneral { get; set; }
        public List<FilaSubidaStockAmazon> Filas { get; set; } = new List<FilaSubidaStockAmazon>();
        /// <summary>Subidas anteriores que Amazon aceptó y no tiene.</summary>
        public List<ComprobacionSubidaStockAmazon> NoAplicadas { get; set; } = new List<ComprobacionSubidaStockAmazon>();
        /// <summary>Amazon ha contestado 403: la aplicación no tiene permiso para escribir en los listados.</summary>
        public bool SinPermiso { get; set; }

        public IEnumerable<FilaSubidaStockAmazon> Aceptadas => Filas.Where(f => f.Resultado == nameof(ResultadoSubidaStockAmazon.Aceptada));
        public IEnumerable<FilaSubidaStockAmazon> NoAceptadas => Filas.Where(f => f.Resultado != nameof(ResultadoSubidaStockAmazon.Aceptada));
    }

    /// <summary>
    /// NestoAPI#917 corte 3: sube a Amazon (o ensaya) lo que dice <see cref="ReglaSubidaStockAmazon"/> con el resultado de UNA pasada de la sombra.
    /// Solo lo llama Hangfire. Cada subida se apunta ANTES de llamar a Amazon: sin poder apuntarla, no se hace.
    /// </summary>
    public class ServicioSubidaStockAmazon
    {
        public const string MODO_ENSAYO = "Ensayo";
        public const string MODO_REAL = "Real";
        public const string MOTIVO_SIN_TABLA = "Falta la tabla dbo.AmazonStockSubidas (Scripts/Issue917_AmazonStockSubidas.sql): no se sube nada hasta que se cree.";
        public const string MOTIVO_SIN_RESPUESTA = "No consta la respuesta de Amazon: compruebe en Seller Central qué cantidad tiene.";
        public const string MOTIVO_SIN_PERMISO = "Amazon no deja a nuestra aplicación escribir en los listados (403). En Seller Central, la aplicación de la SP-API " +
            "necesita el rol «Product Listing» (publicación de productos) o «Inventory and Order Tracking»: hay que pedirlo en el perfil de desarrollador, marcarlo en la " +
            "aplicación y volver a autorizarla.";
        /// <summary>Con tantos errores seguidos la pasada se para: no es cosa de un SKU.</summary>
        public const int ERRORES_SEGUIDOS = 3;
        /// <summary>Más atrás ya no se comprueba si una subida se aplicó.</summary>
        public const int DIAS_VERIFICACION = 7;
        /// <summary>Amazon admite 5 peticiones por segundo y cada SKU son dos.</summary>
        private static readonly TimeSpan PAUSA = TimeSpan.FromMilliseconds(500);

        private readonly IAmazonListadosGateway amazon;
        private readonly IRepositorioSubidaStockAmazon repositorio;
        private readonly Func<DateTime> ahora;
        private readonly Func<TimeSpan, Task> esperar;

        public ServicioSubidaStockAmazon(IAmazonListadosGateway amazon, IRepositorioSubidaStockAmazon repositorio, Func<DateTime> ahora = null,
            Func<TimeSpan, Task> esperar = null)
        {
            this.amazon = amazon ?? throw new ArgumentNullException(nameof(amazon));
            this.repositorio = repositorio ?? throw new ArgumentNullException(nameof(repositorio));
            this.ahora = ahora ?? (() => DateTime.Now);
            this.esperar = esperar ?? Task.Delay;
        }

        public static ServicioSubidaStockAmazon Crear(NVEntities db)
            => new ServicioSubidaStockAmazon(new AmazonListadosGateway(new AmazonCredencialStore(db)), RepositorioSubidaStockAmazonSql.DesdeConfiguracion());

        /// <summary>
        /// Una pasada. Null si está apagada. <paramref name="verificar"/>: comprobar también lo que se subió en pasadas anteriores (la del job sí; el
        /// ensayo a mano no, porque su resultado no va al correo).
        /// </summary>
        public async Task<InformeSubidaStockAmazon> EjecutarAsync(ResultadoStockAmazonSombra sombra, ParametrosSubidaStockAmazon parametros, string usuario, bool verificar)
        {
            if (parametros.Modo == ModoSubidaStockAmazon.Apagado)
            {
                return null;
            }
            DateTime inicio = ahora();
            var informe = new InformeSubidaStockAmazon
            {
                Pasada = inicio.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture),
                Fecha = inicio,
                EsEnsayo = parametros.Modo != ModoSubidaStockAmazon.Encendido,
                SkusEnLista = parametros.Skus.Count
            };
            PlanSubidaStockAmazon plan = ReglaSubidaStockAmazon.Planificar(sombra, parametros, inicio.ToUniversalTime());
            informe.Filas = plan.Filas;
            informe.MotivoGeneral = plan.MotivoGeneral;
            if (!repositorio.TablaExiste())
            {
                Parar(informe, MOTIVO_SIN_TABLA);
                return informe;
            }
            if (verificar)
            {
                informe.NoAplicadas = Verificar(sombra, parametros.TopePorSku, inicio);
            }

            int erroresSeguidos = 0;
            foreach (FilaSubidaStockAmazon fila in informe.Filas)
            {
                bool intentar = fila.Subir;
                try
                {
                    if (intentar)
                    {
                        await SubirAsync(informe, fila, usuario).ConfigureAwait(false);
                    }
                    else
                    {
                        repositorio.Apuntar(Rastro(informe, fila, usuario));
                    }
                }
                catch (Exception ex)
                {
                    ElmahHelper.Log(new Exception($"{SubidaStockAmazonJobsService.ETIQUETA} No se ha podido apuntar el SKU {fila.Sku} en dbo.{RepositorioSubidaStockAmazonSql.TABLA}: {ex.Message}", ex));
                    Parar(informe, "No se ha podido apuntar la subida en la base de datos: la pasada se ha parado.");
                    return informe;
                }
                if (!intentar)
                {
                    continue;
                }
                erroresSeguidos = fila.Resultado == nameof(ResultadoSubidaStockAmazon.Error) ? erroresSeguidos + 1 : 0;
                if (informe.SinPermiso)
                {
                    Parar(informe, MOTIVO_SIN_PERMISO);
                }
                else if (erroresSeguidos >= ERRORES_SEGUIDOS)
                {
                    Parar(informe, $"Amazon ha fallado {ERRORES_SEGUIDOS} veces seguidas: la pasada se ha parado.");
                }
                await esperar(PAUSA).ConfigureAwait(false);
            }
            return informe;
        }

        /// <summary>Un SKU: apuntarlo, leer su ficha en Amazon y cambiar la cantidad. Los fallos de Amazon se quedan en la fila; los de la BD, salen.</summary>
        private async Task SubirAsync(InformeSubidaStockAmazon informe, FilaSubidaStockAmazon fila, string usuario)
        {
            fila.Resultado = nameof(ResultadoSubidaStockAmazon.Error);
            fila.Motivo = ConReactivacion(fila, MOTIVO_SIN_RESPUESTA);
            int id;
            try
            {
                id = repositorio.Apuntar(Rastro(informe, fila, usuario));
            }
            catch
            {
                fila.Resultado = nameof(ResultadoSubidaStockAmazon.NoSubida);
                fila.Motivo = "No se ha podido apuntar en la base de datos: no se ha subido.";
                throw;
            }

            bool enviado = false;
            try
            {
                FichaListadoAmazon ficha = await amazon.LeerAsync(fila.Sku).ConfigureAwait(false);
                if (ficha.Canales.Any(c => !string.Equals(c, AmazonListadosGateway.CANAL_ENVIO_PROPIO, StringComparison.OrdinalIgnoreCase)))
                {
                    Resolver(fila, ResultadoSubidaStockAmazon.NoSubida, ReglaSubidaStockAmazon.MOTIVO_FBA);
                }
                else if (string.IsNullOrWhiteSpace(ficha.ProductType))
                {
                    Resolver(fila, ResultadoSubidaStockAmazon.Error, "Amazon no dice de qué tipo de producto es el listado: no se ha subido.");
                }
                else
                {
                    enviado = true;
                    RespuestaCambioListadoAmazon r = await amazon.CambiarCantidadAsync(fila.Sku, ficha.ProductType, fila.Cantidad.Value, informe.EsEnsayo).ConfigureAwait(false);
                    fila.SubmissionId = r.SubmissionId;
                    fila.Respuesta = r.Avisos;
                    Interpretar(fila, r, informe.EsEnsayo);
                }
            }
            catch (AmazonSpApiException ex)
            {
                informe.SinPermiso = ex.Codigo == 403;
                Resolver(fila, ResultadoSubidaStockAmazon.Error, informe.SinPermiso ? MOTIVO_SIN_PERMISO
                    : ex.Codigo >= 500 && enviado && !informe.EsEnsayo ? $"Amazon ha fallado ({ex.Codigo}). {MOTIVO_SIN_RESPUESTA}"
                    : $"Amazon ha contestado con un error ({ex.Codigo}): no se ha subido.");
                fila.Respuesta = ex.Cuerpo;
            }
            catch (Exception ex)
            {
                Resolver(fila, ResultadoSubidaStockAmazon.Error, enviado && !informe.EsEnsayo ? MOTIVO_SIN_RESPUESTA : "No se ha podido hablar con Amazon: no se ha subido.");
                fila.Respuesta = ex.Message;
            }
            fila.Respuesta = RepositorioSubidaStockAmazonSql.Recortar(fila.Respuesta, RepositorioSubidaStockAmazonSql.LARGO_RESPUESTA);
            repositorio.Completar(id, fila.Resultado, fila.Motivo, fila.Respuesta, fila.SubmissionId);
        }

        private static void Interpretar(FilaSubidaStockAmazon fila, RespuestaCambioListadoAmazon r, bool esEnsayo)
        {
            if (r.Estado == RespuestaCambioListadoAmazon.NO_VALIDO)
            {
                Resolver(fila, ResultadoSubidaStockAmazon.Rechazada, "Amazon no lo acepta: " + (string.IsNullOrWhiteSpace(r.Avisos) ? "no dice por qué." : r.Avisos));
            }
            else if (r.Estado == (esEnsayo ? RespuestaCambioListadoAmazon.VALIDO : RespuestaCambioListadoAmazon.ACEPTADO))
            {
                Resolver(fila, ResultadoSubidaStockAmazon.Aceptada, fila.Reactiva ? ReglaSubidaStockAmazon.NOTA_REACTIVAR : null);
            }
            else if (esEnsayo && r.Estado == RespuestaCambioListadoAmazon.ACEPTADO)
            {
                Resolver(fila, ResultadoSubidaStockAmazon.Error, "Amazon ha contestado al ensayo como si fuera una subida de verdad. " + MOTIVO_SIN_RESPUESTA);
            }
            else
            {
                Resolver(fila, ResultadoSubidaStockAmazon.Error, $"Amazon ha contestado algo que no se entiende ({r.Estado ?? "sin estado"}). {MOTIVO_SIN_RESPUESTA}");
            }
        }

        private static void Resolver(FilaSubidaStockAmazon fila, ResultadoSubidaStockAmazon resultado, string motivo)
        {
            fila.Resultado = resultado.ToString();
            fila.Motivo = resultado == ResultadoSubidaStockAmazon.Aceptada ? motivo : ConReactivacion(fila, motivo);
        }

        /// <summary>También en lo que no sale bien se ve que era un listado inactivo a 0.</summary>
        private static string ConReactivacion(FilaSubidaStockAmazon fila, string motivo) => fila.Reactiva ? "Estaba inactivo a 0. " + motivo : motivo;

        /// <summary>Lo que aún no se había intentado se queda sin subir, con el motivo.</summary>
        private static void Parar(InformeSubidaStockAmazon informe, string motivo)
        {
            informe.MotivoGeneral = motivo;
            foreach (FilaSubidaStockAmazon fila in informe.Filas.Where(f => f.Subir
                && (f.Motivo == null || f.Motivo == ReglaSubidaStockAmazon.NOTA_REACTIVAR) && f.Resultado == nameof(ResultadoSubidaStockAmazon.NoSubida)))
            {
                fila.Subir = false;
                fila.Motivo = motivo;
            }
        }

        private List<ComprobacionSubidaStockAmazon> Verificar(ResultadoStockAmazonSombra sombra, int tope, DateTime fecha)
        {
            try
            {
                List<ComprobacionSubidaStockAmazon> comprobadas = ReglaSubidaStockAmazon.Verificar(repositorio.LeerPorVerificar(fecha.AddDays(-DIAS_VERIFICACION)), sombra, tope);
                foreach (ComprobacionSubidaStockAmazon c in comprobadas)
                {
                    repositorio.Verificar(c.Subida.Id, c.Verificacion.ToString(), c.Motivo, fecha);
                }
                return comprobadas.Where(c => c.Verificacion == VerificacionSubidaStockAmazon.NoAplicada).ToList();
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{SubidaStockAmazonJobsService.ETIQUETA} No se han podido comprobar las subidas anteriores: {ex.Message}", ex));
                return new List<ComprobacionSubidaStockAmazon>();
            }
        }

        private static RastroSubidaStockAmazon Rastro(InformeSubidaStockAmazon informe, FilaSubidaStockAmazon fila, string usuario) => new RastroSubidaStockAmazon
        {
            Pasada = informe.Pasada,
            Fecha = informe.Fecha,
            Usuario = usuario,
            Modo = informe.EsEnsayo ? MODO_ENSAYO : MODO_REAL,
            Sku = fila.Sku,
            Producto = fila.Producto,
            CantidadAntes = fila.CantidadAntes,
            CantidadSubida = fila.Cantidad,
            Resultado = fila.Resultado,
            Motivo = fila.Motivo,
            Reactiva = fila.Reactiva
        };
    }

    /// <summary>
    /// La subida dentro del job <see cref="StockAmazonSombraJobsService.JOB_ID"/> (tras calcular y antes del correo) y el ensayo a mano. Nada de aquí
    /// lanza: un fallo de la subida no puede tumbar ni la sombra ni el correo.
    /// </summary>
    public static class SubidaStockAmazonJobsService
    {
        public const string ETIQUETA = "[Subida de stock a Amazon]";
        public const string USUARIO_JOB = "Job " + StockAmazonSombraJobsService.JOB_ID;

        /// <summary>Con el interruptor recién leído (sin caché: apagarlo se nota en la siguiente pasada). Null si está apagada.</summary>
        public static async Task<InformeSubidaStockAmazon> TrasLaSombra(ResultadoStockAmazonSombra sombra)
        {
            using (var db = new NVEntities())
            {
                return await TrasLaSombra(sombra, new LectorParametrosUsuario(), () => ServicioSubidaStockAmazon.Crear(db), ElmahHelper.Log).ConfigureAwait(false);
            }
        }

        internal static async Task<InformeSubidaStockAmazon> TrasLaSombra(ResultadoStockAmazonSombra sombra, ILectorParametrosUsuario parametros,
            Func<ServicioSubidaStockAmazon> servicio, Action<Exception> registrar)
        {
            ParametrosSubidaStockAmazon p = null;
            try
            {
                p = ParametrosSubidaStockAmazon.Leer(parametros);
                return p.Modo == ModoSubidaStockAmazon.Apagado ? null : await Pasada(sombra, p, servicio, USUARIO_JOB, true, registrar).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{ETIQUETA} La pasada ha fallado: {ex.Message}", ex));
                // Con la subida encendida, el correo tiene que decir que ha fallado
                return p == null ? null : new InformeSubidaStockAmazon
                {
                    Fecha = DateTime.Now,
                    EsEnsayo = p.Modo != ModoSubidaStockAmazon.Encendido,
                    SkusEnLista = p.Skus.Count,
                    MotivoGeneral = "La subida automática ha fallado antes de terminar (el motivo está en ELMAH)."
                };
            }
        }

        /// <summary>Si la sombra falla no se sube nada; con la subida encendida, se dice.</summary>
        public static void SombraFallida() => SombraFallida(new LectorParametrosUsuario(), ElmahHelper.Log);

        internal static void SombraFallida(ILectorParametrosUsuario parametros, Action<Exception> registrar)
        {
            try
            {
                if (ParametrosSubidaStockAmazon.Leer(parametros).Modo != ModoSubidaStockAmazon.Apagado)
                {
                    registrar(new Exception($"{ETIQUETA} No se ha subido nada: el cálculo del stock de esta pasada ha fallado (el motivo está en «{StockAmazonSombraJobsService.ETIQUETA}»)."));
                }
            }
            catch (Exception ex)
            {
                registrar(new Exception($"{ETIQUETA} No se ha subido nada y no se ha podido leer el interruptor: {ex.Message}", ex));
            }
        }

        /// <summary>
        /// El ensayo a mano (POST api/CanalesExternos/Amazon/Stock/Subida/Ensayo, por Hangfire): informe de Amazon nuevo, cálculo nuevo y la pasada
        /// SIEMPRE en ensayo, diga lo que diga el interruptor.
        /// </summary>
        [Hangfire.AutomaticRetry(Attempts = 0)]
        public static async Task EjecutarEnsayo(string usuario)
        {
            try
            {
                if (!InterruptorStockAmazonSombra.Encendido())
                {
                    return;
                }
                using (var db = new NVEntities())
                {
                    ServicioStockAmazonSombra sombra = ServicioStockAmazonSombra.Crear(db);
                    ResultadoStockAmazonSombra resultado = await CacheStockAmazonSombra
                        .ObtenerAsync(() => sombra.CalcularAsync(refrescarInforme: true), recalcular: true, DateTime.Now)
                        .ConfigureAwait(false);
                    resultado.Subida = await Ensayar(resultado, new LectorParametrosUsuario(), () => ServicioSubidaStockAmazon.Crear(db), usuario, ElmahHelper.Log).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"{ETIQUETA} El ensayo ha fallado: {ex.Message}", ex));
            }
        }

        internal static Task<InformeSubidaStockAmazon> Ensayar(ResultadoStockAmazonSombra sombra, ILectorParametrosUsuario parametros,
            Func<ServicioSubidaStockAmazon> servicio, string usuario, Action<Exception> registrar)
        {
            ParametrosSubidaStockAmazon p = ParametrosSubidaStockAmazon.Leer(parametros);
            p.Modo = ModoSubidaStockAmazon.Ensayo;
            return Pasada(sombra, p, servicio, usuario, false, registrar);
        }

        /// <summary>Lo común a la pasada del job y al ensayo a mano: ejecutar y dejar UNA entrada en ELMAH.</summary>
        private static async Task<InformeSubidaStockAmazon> Pasada(ResultadoStockAmazonSombra sombra, ParametrosSubidaStockAmazon parametros,
            Func<ServicioSubidaStockAmazon> servicio, string usuario, bool verificar, Action<Exception> registrar)
        {
            InformeSubidaStockAmazon informe = await servicio().EjecutarAsync(sombra, parametros, usuario, verificar).ConfigureAwait(false);
            registrar(new Exception(Resumen(informe)));
            return informe;
        }

        /// <summary>El texto de la pasada para ELMAH.</summary>
        public static string Resumen(InformeSubidaStockAmazon i)
        {
            var sb = new StringBuilder();
            sb.Append($"{ETIQUETA} {(i.EsEnsayo ? "ENSAYO, no se ha cambiado nada en Amazon" : "SUBIDA REAL")}. Pasada {i.Pasada}: {i.SkusEnLista} SKU en la lista, " +
                $"{i.Aceptadas.Count()} {(i.EsEnsayo ? "que Amazon aceptaría" : "subidos")}, {i.NoAceptadas.Count()} no.");
            if (i.MotivoGeneral != null)
            {
                sb.Append(" ATENCIÓN: ").Append(i.MotivoGeneral);
            }
            if (i.NoAplicadas.Count > 0)
            {
                sb.Append(" No aplicadas de pasadas anteriores: ")
                    .Append(string.Join("; ", i.NoAplicadas.Select(n => $"{n.Subida.Sku}{(n.Motivo == null ? $" se subió a {n.Subida.CantidadSubida} y Amazon tiene {n.CantidadAmazon ?? 0}" : $": {n.Motivo.TrimEnd('.')}")}"))).Append('.');
            }
            foreach (FilaSubidaStockAmazon f in i.Filas)
            {
                sb.Append($" · {f.Sku}: {f.CantidadAntes?.ToString() ?? "-"} → {f.Cantidad?.ToString() ?? "-"} {f.Resultado}{(f.Motivo == null ? string.Empty : $" ({f.Motivo})")}");
            }
            return sb.ToString();
        }
    }

    /// <summary>El bloque «Subida automática» del correo diario de Enrique. Sin precios, márgenes ni costes.</summary>
    public static class BloqueSubidaStockAmazon
    {
        public const string AVISO_ENSAYO = "ENSAYO: no se ha cambiado nada en Amazon";

        public static string Html(InformeSubidaStockAmazon i)
        {
            var s = new StringBuilder();
            List<FilaSubidaStockAmazon> aceptadas = i.Aceptadas.ToList();
            List<FilaSubidaStockAmazon> no = i.NoAceptadas.ToList();
            s.Append("<h3 style=\"margin:20px 0 8px 0;font-family:Arial,Helvetica,sans-serif;font-size:16px;color:#222222;\">Subida automática</h3>");
            s.Append(ReglaCorreoStockAmazonSombra.P(i.EsEnsayo
                ? $"<strong style=\"color:#b00020;\">{AVISO_ENSAYO}.</strong> Es lo que se habría subido."
                : aceptadas.Count > 0 ? "<strong>Subida de verdad:</strong> estas cantidades se han mandado a Amazon."
                : "Hoy no se ha subido ninguna cantidad a Amazon."));
            s.Append(ReglaCorreoStockAmazonSombra.P($"{i.SkusEnLista} SKU en la lista, {aceptadas.Count} {(i.EsEnsayo ? "que Amazon aceptaría" : "subidos")}."));
            if (i.MotivoGeneral != null)
            {
                s.Append(ReglaCorreoStockAmazonSombra.P($"<strong style=\"color:#b00020;\">Atención:</strong> {E(i.MotivoGeneral)}"));
            }
            if (aceptadas.Count > 0)
            {
                Tabla(s, new[] { "SKU", "Nombre", "Cantidad", "Nota" }, aceptadas.Select(f => new[] { f.Sku, f.Nombre, $"de {Numero(f.CantidadAntes)} a {Numero(f.Cantidad)}", f.Motivo }));
            }
            if (no.Count > 0)
            {
                s.Append(ReglaCorreoStockAmazonSombra.P("<br>No se han subido:"));
                Tabla(s, new[] { "SKU", "Nombre", "En Amazon", "Calculado", "Por qué" },
                    no.Select(f => new[] { f.Sku, f.Nombre, Numero(f.CantidadAntes), Numero(f.Cantidad), f.Motivo }));
            }
            List<ComprobacionSubidaStockAmazon> sinReactivar = i.NoAplicadas.Where(n => n.Motivo != null).ToList();
            if (sinReactivar.Count > 0)
            {
                s.Append(ReglaCorreoStockAmazonSombra.P("<br><strong style=\"color:#b00020;\">Estos listados estaban inactivos a 0, se subieron y no se han reactivado:</strong>"));
                Tabla(s, new[] { "SKU", "Nombre", "Subido el", "Qué hay que mirar" }, sinReactivar.Select(n => new[]
                {
                    n.Subida.Sku, n.Nombre, n.Subida.Fecha.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), n.Motivo
                }));
            }
            List<ComprobacionSubidaStockAmazon> otras = i.NoAplicadas.Where(n => n.Motivo == null).ToList();
            if (otras.Count > 0)
            {
                s.Append(ReglaCorreoStockAmazonSombra.P("<br><strong style=\"color:#b00020;\">Amazon aceptó estas subidas y no las tiene.</strong> " +
                    "Puede ser que Amazon no las haya aplicado, que alguien las haya cambiado después o una venta que aún no ha entrado en Nesto:"));
                Tabla(s, new[] { "SKU", "Nombre", "Subido el", "Se subió", "Tiene Amazon" }, otras.Select(n => new[]
                {
                    n.Subida.Sku, n.Nombre, n.Subida.Fecha.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), Numero(n.Subida.CantidadSubida), Numero(n.CantidadAmazon)
                }));
            }
            return s.ToString();
        }

        private static string Numero(int? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "-";

        private static string E(string texto) => WebUtility.HtmlEncode(texto ?? string.Empty);

        private static void Tabla(StringBuilder s, string[] cabeceras, IEnumerable<string[]> filas)
        {
            const string th = "padding:4px 8px;border:1px solid #cccccc;background-color:#eeeeee;text-align:left;font-size:13px;";
            const string td = "padding:4px 8px;border:1px solid #dddddd;font-size:13px;";
            s.Append("<table role=\"presentation\" cellspacing=\"0\" cellpadding=\"0\" border=\"0\" style=\"border-collapse:collapse;\"><tr>");
            s.Append(string.Concat(cabeceras.Select(c => $"<th style=\"{th}\">{E(c)}</th>"))).Append("</tr>");
            foreach (string[] fila in filas)
            {
                s.Append("<tr>").Append(string.Concat(fila.Select(c => $"<td style=\"{td}\">{E(c)}</td>"))).Append("</tr>");
            }
            s.Append("</table>");
        }
    }
}
