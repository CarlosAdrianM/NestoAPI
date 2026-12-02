using System;
using System.Threading.Tasks;

namespace NestoAPI.Infraestructure.Direcciones
{
    /// <summary>Incidencia 1540: lo que sale de contrastar el CP de Google.</summary>
    public class ResultadoCodigoPostalGoogle
    {
        public DecisionCodigoPostalGoogle Decision { get; set; }
        /// <summary>El CP que hay que usar (el corregido o, en cualquier otro caso, el de Google tal cual).</summary>
        public string CodigoPostal { get; set; }
        /// <summary>El que dio Google (o el que mandó el cliente).</summary>
        public string CodigoPostalGoogle { get; set; }
        /// <summary>El que dio la segunda fuente; null si no se le preguntó o no dio nada.</summary>
        public string CodigoPostalSegundaFuente { get; set; }
        public bool Corregido => Decision == DecisionCodigoPostalGoogle.Corregido;
    }

    /// <summary>
    /// Incidencia 1540: el núcleo único para contrastar un CP de Google que no está en nuestra tabla. Lo usan el origen
    /// (GET api/Direcciones/Detalle y DesdeCoordenadas) y la red del alta y la modificación de clientes
    /// (ComprobarDatosGenerales y AsegurarCodigoPostal). NUNCA lanza: si algo falla, se sigue como hoy.
    /// </summary>
    public interface IResolvedorCodigoPostal
    {
        /// <param name="codigoPostal">El CP de Google (o el que manda el cliente).</param>
        /// <param name="paisIso">ISO-2 de la dirección; vacío = España.</param>
        /// <param name="latitud">Si hay coordenadas, se pregunta por ellas (más fiable que el texto); si no dan nada, por la dirección.</param>
        /// <param name="direccion">Calle y número.</param>
        Task<ResultadoCodigoPostalGoogle> Resolver(string codigoPostal, string paisIso, double? latitud, double? longitud, string direccion, string poblacion);
    }

    public class ResolvedorCodigoPostal : IResolvedorCodigoPostal
    {
        internal const string PREFIJO_CORREGIDO = "[CP de Google corregido]";
        internal const string PREFIJO_SIN_CONTRASTAR = "[CP de Google sin contrastar]";
        private static readonly TimeSpan TIEMPO_MAXIMO = TimeSpan.FromSeconds(3.5);

        private readonly IFuenteCodigoPostal fuente;
        private readonly Func<string, Task<bool>> existeEnTabla;
        private readonly Action<string> rastro;
        private readonly TimeSpan tiempoMaximo;

        /// <summary>Producción: CartoCiudad, la tabla CodigosPostales de la empresa por defecto y ELMAH.</summary>
        public ResolvedorCodigoPostal(IServicioGestorClientes servicio)
            : this(new FuenteCodigoPostalCartoCiudad(),
                  async cp => await servicio.BuscarCodigoPostal(Models.Constantes.Empresas.EMPRESA_POR_DEFECTO, cp).ConfigureAwait(false) != null)
        { }

        /// <param name="existeEnTabla">¿Está el CP en CodigosPostales (empresa por defecto)?</param>
        /// <param name="rastro">Dónde se apunta lo corregido y lo que no se ha podido contrastar (por defecto, ELMAH).</param>
        /// <param name="tiempoMaximo">Cuánto se espera a cada pregunta a la segunda fuente (por defecto 3,5 s).</param>
        public ResolvedorCodigoPostal(IFuenteCodigoPostal fuente, Func<string, Task<bool>> existeEnTabla, Action<string> rastro = null, TimeSpan? tiempoMaximo = null)
        {
            this.fuente = fuente;
            this.existeEnTabla = existeEnTabla;
            this.rastro = rastro ?? (m => ElmahHelper.Log(new Exception(m)));
            this.tiempoMaximo = tiempoMaximo ?? TIEMPO_MAXIMO;
        }

        public async Task<ResultadoCodigoPostalGoogle> Resolver(string codigoPostal, string paisIso, double? latitud, double? longitud, string direccion, string poblacion)
        {
            string google = codigoPostal?.Trim();
            ResultadoCodigoPostalGoogle resultado = new ResultadoCodigoPostalGoogle
            {
                Decision = DecisionCodigoPostalGoogle.SinCambios,
                CodigoPostal = google,
                CodigoPostalGoogle = google
            };
            try
            {
                if (string.IsNullOrEmpty(google) || GestorClientes.EsPaisExtranjero(paisIso))
                {
                    return resultado;
                }
                bool existe;
                try
                {
                    existe = await existeEnTabla(google).ConfigureAwait(false);
                }
                catch
                {
                    return resultado; // sin la tabla no se sabe nada: como hoy
                }
                if (!ReglaCodigoPostalGoogle.HayQueContrastar(google, paisIso, existe))
                {
                    return resultado;
                }

                string motivoSinRespuesta = null;
                string segunda = null;
                if (latitud.HasValue && longitud.HasValue)
                {
                    (segunda, motivoSinRespuesta) = await Preguntar(() => fuente.CodigoPostalPorCoordenadas(latitud.Value, longitud.Value)).ConfigureAwait(false);
                }
                if (string.IsNullOrWhiteSpace(segunda) && !string.IsNullOrWhiteSpace(direccion))
                {
                    string motivoTexto;
                    (segunda, motivoTexto) = await Preguntar(() => fuente.CodigoPostalPorDireccion(direccion, poblacion, ReglaCodigoPostalGoogle.CodigoProvincia(google))).ConfigureAwait(false);
                    motivoSinRespuesta = motivoTexto ?? motivoSinRespuesta;
                }
                segunda = segunda?.Trim();
                resultado.CodigoPostalSegundaFuente = string.IsNullOrEmpty(segunda) ? null : segunda;

                bool segundaExiste = false;
                if (resultado.CodigoPostalSegundaFuente != null && segunda != google)
                {
                    try
                    {
                        segundaExiste = await existeEnTabla(segunda).ConfigureAwait(false);
                    }
                    catch
                    {
                        segundaExiste = false;
                    }
                }

                resultado.Decision = ReglaCodigoPostalGoogle.Decidir(google, resultado.CodigoPostalSegundaFuente, segundaExiste);
                string donde = DescribirDireccion(direccion, poblacion);
                switch (resultado.Decision)
                {
                    case DecisionCodigoPostalGoogle.Corregido:
                        resultado.CodigoPostal = segunda;
                        Apuntar($"{PREFIJO_CORREGIDO} {google} → {segunda}, dirección {donde} (según {fuente.Nombre}; el {google} no está en la tabla de códigos postales)");
                        break;
                    case DecisionCodigoPostalGoogle.SinContrastar:
                        string porque = resultado.CodigoPostalSegundaFuente == null
                            ? (motivoSinRespuesta != null ? $"{fuente.Nombre} no contesta ({motivoSinRespuesta})" : $"{fuente.Nombre} no encuentra la dirección")
                            : ReglaCodigoPostalGoogle.MismaProvincia(google, segunda)
                                ? $"{fuente.Nombre} da el {segunda}, que tampoco está en la tabla"
                                : $"{fuente.Nombre} da el {segunda}, de otra provincia";
                        Apuntar($"{PREFIJO_SIN_CONTRASTAR} {google}, dirección {donde}: {porque}. Se sigue con el de Google; revíselo a mano.");
                        break;
                }
                return resultado;
            }
            catch (Exception ex)
            {
                // Nunca lanza: lo de hoy.
                Apuntar($"{PREFIJO_SIN_CONTRASTAR} {google}: error al contrastarlo ({ex.Message}). Se sigue con el de Google.");
                return new ResultadoCodigoPostalGoogle { Decision = DecisionCodigoPostalGoogle.SinContrastar, CodigoPostal = google, CodigoPostalGoogle = google };
            }
        }

        /// <summary>Una pregunta a la segunda fuente con tiempo máximo; nunca lanza (devuelve el motivo).</summary>
        private async Task<(string CodigoPostal, string Motivo)> Preguntar(Func<Task<string>> pregunta)
        {
            Task<string> tarea;
            try
            {
                tarea = pregunta();
            }
            catch (Exception ex)
            {
                return (null, ex.Message);
            }
            Task ganadora = await Task.WhenAny(tarea, Task.Delay(tiempoMaximo)).ConfigureAwait(false);
            if (ganadora != tarea)
            {
                // Que su excepción, si llega tarde, no quede sin observar.
                _ = tarea.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                return (null, "tiempo agotado");
            }
            try
            {
                return (await tarea.ConfigureAwait(false), null);
            }
            catch (Exception ex)
            {
                return (null, ex is TaskCanceledException ? "tiempo agotado" : ex.Message);
            }
        }

        private void Apuntar(string mensaje)
        {
            try
            {
                rastro(mensaje);
            }
            catch
            {
                // El rastro nunca rompe nada.
            }
        }

        private static string DescribirDireccion(string direccion, string poblacion)
        {
            string texto = FuenteCodigoPostalCartoCiudad.TextoBusqueda(direccion, poblacion);
            return texto == null ? "(sin dirección)" : $"«{texto}»";
        }

        /// <summary>
        /// Incidencia 1540, en el ORIGEN: contrasta el CP del detalle de Google (Detalle y DesdeCoordenadas) y, si se
        /// corrige, lo cambia en <see cref="Models.Direcciones.DireccionDetalleDTO.CodigoPostal"/> y en la dirección
        /// formateada, y deja el de Google en <see cref="Models.Direcciones.DireccionDetalleDTO.CodigoPostalGoogle"/>.
        /// Así lo corrigen Nesto, NestoApp y TNV sin tocarlos. Nunca lanza.
        /// </summary>
        /// <param name="latitud">Las coordenadas a usar; sin ellas, las del propio detalle.</param>
        public static async Task<Models.Direcciones.DireccionDetalleDTO> ContrastarDetalle(IResolvedorCodigoPostal resolvedor,
            Models.Direcciones.DireccionDetalleDTO detalle, double? latitud = null, double? longitud = null)
        {
            if (resolvedor == null || detalle == null || string.IsNullOrWhiteSpace(detalle.CodigoPostal))
            {
                return detalle;
            }
            ResultadoCodigoPostalGoogle resultado;
            try
            {
                resultado = await resolvedor.Resolver(detalle.CodigoPostal, detalle.PaisIso,
                    latitud ?? detalle.Latitud, longitud ?? detalle.Longitud,
                    detalle.DireccionCalleNumero ?? detalle.Calle, detalle.Poblacion).ConfigureAwait(false);
            }
            catch
            {
                return detalle;
            }
            if (resultado == null || !resultado.Corregido || string.IsNullOrWhiteSpace(resultado.CodigoPostal))
            {
                return detalle;
            }
            string deGoogle = detalle.CodigoPostal.Trim();
            detalle.CodigoPostalGoogle = deGoogle;
            detalle.CodigoPostal = resultado.CodigoPostal;
            if (!string.IsNullOrEmpty(detalle.DireccionFormateada))
            {
                detalle.DireccionFormateada = detalle.DireccionFormateada.Replace(deGoogle, resultado.CodigoPostal);
            }
            return detalle;
        }

        /// <summary>No contrasta nada (para los usos que no lo necesitan, como los tests antiguos del controlador).</summary>
        public static readonly IResolvedorCodigoPostal Ninguno = new ResolvedorNinguno();

        private class ResolvedorNinguno : IResolvedorCodigoPostal
        {
            public Task<ResultadoCodigoPostalGoogle> Resolver(string codigoPostal, string paisIso, double? latitud, double? longitud, string direccion, string poblacion)
                => Task.FromResult(new ResultadoCodigoPostalGoogle { Decision = DecisionCodigoPostalGoogle.SinCambios, CodigoPostal = codigoPostal?.Trim(), CodigoPostalGoogle = codigoPostal?.Trim() });
        }
    }
}
