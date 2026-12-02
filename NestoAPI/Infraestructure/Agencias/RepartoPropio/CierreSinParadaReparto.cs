using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using NestoAPI.Infraestructure.NotasEntrega;
using NestoAPI.Models;
using NestoAPI.Models.Agencias;
using Newtonsoft.Json;

namespace NestoAPI.Infraestructure.Agencias.RepartoPropio
{
    /// <summary>POST api/RepartoPropio/Envios/{id}/DarPorEntregado (sugerencia 1560, 02/12/26).</summary>
    public class DarPorEntregadoRepartoDTO
    {
        /// <summary>Obligatorio (≤ 500): por qué se da por entregado desde la oficina («Lo entregó Miguel el 27/11 sin leer los bultos»).</summary>
        public string Motivo { get; set; }
        /// <summary>Cuándo se entregó, si se sabe (no futura ni anterior al envío). Sin ella, ahora.</summary>
        public DateTime? FechaEntrega { get; set; }
        /// <summary>Opcional: con la misma clave, la misma respuesta (como Entregar).</summary>
        public Guid? ClaveIdempotencia { get; set; }
    }

    /// <summary>
    /// Sugerencia 1560 (Almacén, 02/12/26): envíos del reparto propio que salían todos los días en Agencias › Retrasados y en el manifiesto
    /// porque nadie los cerró en la parada. LAS REGLAS, puras:
    /// <list type="bullet">
    /// <item><see cref="CerrarRecogidaAlDescargar"/>: una RECOGIDA cuyos bultos NR se recogieron y se han descargado en Algete está hecha, aunque el
    /// repartidor no pulsara «Recogido» en la parada (envíos 251436 y 251530).</item>
    /// <item><see cref="MotivoNoDarPorEntregado"/>: cuándo la oficina puede dar por entregado un envío que se entregó sin leer nada (251511 y
    /// 251512). «Dar por cerrado» sigue prohibido en la 14 (CIERRE_NO_PERMITIDO): esto lo deja ENTREGADO, con su prueba y su historia,
    /// como lo haría el repartidor.</item>
    /// </list>
    /// </summary>
    public static class ReglasCierreSinParada
    {
        public const int MAXIMO_MOTIVO = 500;
        public const string CODIGO_CON_REEMBOLSO = "CON_REEMBOLSO";
        public const string CODIGO_PENDIENTE_DECIDIR = "RECOGIDA_PENDIENTE_DECIDIR";

        /// <summary>¿Se cierra como «Recogido» la parada de esta recogida al descargar (o volver a leer descargado) su bulto NR?</summary>
        public static bool CerrarRecogidaAlDescargar(EnviosAgencia envio, bool esRecogida)
            => envio != null && esRecogida
               && envio.Agencia == Constantes.Agencias.AGENCIA_REPARTO_PROPIO
               && (envio.Estado == Constantes.Agencias.ESTADO_TRAMITADO
                   || (envio.Estado == Constantes.Agencias.ESTADO_INCIDENTADO && !PendienteDeDecidir(envio)));

        /// <summary>
        /// Null si la oficina lo puede dar por entregado; si no, (código del 409 o null, mensaje de usted). El envío tiene que ser de la 14 y estar
        /// en reparto (Tramitado o Incidentado), sin bultos en ninguna furgoneta (el candado, «manda el bulto»), sin reembolso (el cobro lo registra
        /// el repartidor), sin ser nota de cobro y, si es una recogida «no recogida», no pendiente de que Almacén decida.
        /// </summary>
        public static (string Codigo, string Mensaje)? MotivoNoDarPorEntregado(EnviosAgencia envio, bool esRecogida, bool esCobro, BultosEnFurgoneta furgoneta, DateTime ahora)
        {
            if (envio.Estado == Constantes.Agencias.ESTADO_ENTREGADO)
            {
                return (null, $"El envío {envio.Numero} ya está entregado.");
            }
            if (envio.Estado != Constantes.Agencias.ESTADO_TRAMITADO && envio.Estado != Constantes.Agencias.ESTADO_INCIDENTADO)
            {
                return (null, $"El envío {envio.Numero} no está en reparto ({ServicioRepartoPropio.EstadoTexto(envio.Estado)}): no se puede dar por entregado.");
            }
            if (esCobro)
            {
                return (null, $"El envío {envio.Numero} es una nota de cobro: el cobro lo registra el repartidor en Ariadna, no se da por entregado desde la oficina.");
            }
            if (envio.Reembolso > 0)
            {
                return (CODIGO_CON_REEMBOLSO, $"El envío {envio.Numero} lleva {envio.Reembolso.ToString("N2", new CultureInfo("es-ES"))} € de reembolso: " +
                    "desde la oficina no se da por entregado, porque el cobro tiene que quedar registrado. Que lo entregue el repartidor en Ariadna con su cobro.");
            }
            if (esRecogida && PendienteDeDecidir(envio))
            {
                return (CODIGO_PENDIENTE_DECIDIR, $"La recogida del envío {envio.Numero} está «No recogida», pendiente de que Almacén decida: " +
                    "use Reprogramar o Anular en Recogidas no hechas.");
            }
            if (furgoneta != null)
            {
                return (CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA, CandadoFurgonetaEnvio.MensajeEnvio(envio.Numero, furgoneta, ahora));
            }
            return null;
        }

        /// <summary>La línea de EnviosHistoria (Campo «Nota») del cierre desde la oficina.</summary>
        public static string NotaOficina(string usuario, string motivo)
            => $"Dado por entregado desde la oficina por {ServicioRepartoPropio.NombreRepartidor(usuario)}: {motivo}";

        /// <summary>La línea de EnviosHistoria (Campo «Nota») de la recogida cerrada al descargar.</summary>
        public static string NotaRecogidaDescargada(string codigo, string repartidor)
            => $"Recogida cerrada al descargar {codigo} en Algete: {repartidor} no la marcó «Recogido» en la parada.";

        private static bool PendienteDeDecidir(EnviosAgencia envio)
            => envio.FechaEntrega.HasValue && envio.FechaEntrega.Value.Date == FechaRepartoPropio.FECHA_PENDIENTE_DECIDIR.Date;
    }

    public partial class ServicioRepartoPropio
    {
        /// <summary>
        /// Sugerencia 1560 (02/12/26): la oficina (Almacén, Dirección, Informática: lo comprueba el controlador) da por ENTREGADO un envío del
        /// reparto propio que se entregó sin leer nada en la parada. Lo deja exactamente como una entrega del repartidor (el mismo camino:
        /// prueba de entrega, historia, Estado 2 y DetalleEstado), más una línea «Nota» en EnviosHistoria con quién y por qué, y una señal
        /// de calidad informativa (<see cref="Calidad.TiposEventoCalidad.ENTREGA_REPARTO_DESDE_OFICINA"/>). 400 sin motivo o con una fecha
        /// imposible; 404; 409 (ya entregado, no en reparto, nota de cobro, CON_REEMBOLSO, RECOGIDA_PENDIENTE_DECIDIR, EN_FURGONETA).
        /// </summary>
        public async Task<ResultadoReparto<EstadoEnvioRepartoDTO>> DarPorEntregado(int envioId, DarPorEntregadoRepartoDTO peticion, string usuario,
            OrigenPeticionReparto origen = null)
        {
            string motivo = Limpio(peticion?.Motivo);
            if (motivo == null)
            {
                return Invalido("Diga por qué lo da por entregado: el motivo es obligatorio.");
            }
            if (motivo.Length > ReglasCierreSinParada.MAXIMO_MOTIVO)
            {
                return Invalido($"El motivo no puede pasar de {ReglasCierreSinParada.MAXIMO_MOTIVO} caracteres.");
            }
            if (envioId <= 0)
            {
                return NoEncontrado(envioId);
            }
            EnviosAgencia envio = await repositorio.LeerEnvio(envioId).ConfigureAwait(false);
            if (envio == null || envio.Agencia != Constantes.Agencias.AGENCIA_REPARTO_PROPIO)
            {
                return NoEncontrado(envioId);
            }
            DateTime momento = ahora();
            DateTime fechaEntrega = peticion.FechaEntrega ?? momento;
            if (fechaEntrega > momento.AddMinutes(5))
            {
                return Invalido("La fecha de entrega no puede ser futura.");
            }
            if (fechaEntrega.Date < envio.Fecha.Date)
            {
                return Invalido($"La fecha de entrega no puede ser anterior al envío ({envio.Fecha:dd/MM/yyyy}).");
            }
            Guid clave = peticion.ClaveIdempotencia ?? Guid.NewGuid();
            // Un reintento con la misma clave: la misma respuesta (antes de mirar el estado, que ya es Entregado)
            ResultadoReparto<EstadoEnvioRepartoDTO> repetida = await YaRegistrada(clave, envioId, PruebaEntregaReparto.TIPO_ENTREGA).ConfigureAwait(false);
            if (repetida != null)
            {
                return repetida;
            }

            NotaParadaReparto nota = await NotaDe(envio.Pedido).ConfigureAwait(false);
            bool recogida = nota?.EsRecogida == true;
            List<MovimientoBultoReparto> historia = await HistoriaFurgonetaEnvio(envio).ConfigureAwait(false);
            BultosEnFurgoneta furgoneta = CandadoFurgonetaEnvio.QuienLoLleva(envio.Numero, envio.Pedido, historia);
            (string Codigo, string Mensaje)? no = ReglasCierreSinParada.MotivoNoDarPorEntregado(envio, recogida, nota?.EsCobro == true, furgoneta, momento);
            if (no.HasValue)
            {
                return new ResultadoReparto<EstadoEnvioRepartoDTO>
                {
                    Tipo = TipoResultadoReparto.Conflicto,
                    Mensaje = no.Value.Mensaje,
                    Codigo = no.Value.Codigo,
                    Detalles = no.Value.Codigo == CandadoFurgonetaEnvio.CODIGO_EN_FURGONETA ? (object)furgoneta : null
                };
            }

            ResultadoReparto<EstadoEnvioRepartoDTO> resultado = await EntregarEnvio(envioId, new EntregaRepartoDTO
            {
                ClaveIdempotencia = clave,
                FechaHora = fechaEntrega,
                Observaciones = Recortar("Dado por entregado desde la oficina: " + motivo, MAXIMO_TEXTO),
                BultosRecogidos = recogida ? NrRecogidos(historia, envio.Pedido) : null
            }, usuario, ReglasCierreSinParada.NotaOficina(usuario, motivo)).ConfigureAwait(false);
            if (resultado.Tipo == TipoResultadoReparto.Ok && resultado.Contenido?.EsNueva == true)
            {
                string repartidor = historia.Where(m => m.Tipo == TiposMovimientoBulto.CARGADO || m.Tipo == TiposMovimientoBulto.RECOGIDO)
                    .OrderByDescending(m => m.FechaHora).Select(m => m.Usuario?.Trim()).FirstOrDefault();
                ApuntarCalidad(Calidad.TiposEventoCalidad.ENTREGA_REPARTO_DESDE_OFICINA, usuario, envio, null, new
                {
                    Envio = envio.Numero,
                    Recogida = recogida,
                    Motivo = motivo,
                    FechaEntrega = fechaEntrega,
                    Lecturas = historia.Count,
                    Repartidor = repartidor
                });
            }
            Avisar(resultado.Tipo, usuario, RepartoCambiadoDTO.MOTIVO_ENTREGA, origen);
            return resultado;
        }

        /// <summary>
        /// Sugerencia 1560 (02/12/26, envíos 251436 y 251530): el bulto NR de una recogida se ha descargado en Algete (o se vuelve a leer ya
        /// descargado) y su parada sigue en reparto porque el repartidor no pulsó «Recogido». Se cierra como si lo hubiera pulsado (el mismo
        /// camino que Entregar: prueba, historia, Estado 2), con la fecha y el usuario de la primera lectura «Recogido» de la nota, los bultos NR
        /// recogidos, una línea «Nota» en la historia y la señal de calidad <see cref="Calidad.TiposEventoCalidad.RECOGIDA_SIN_MARCAR"/>
        /// (imputada a quien la recogió). Clave derivada de la de la descarga. Nunca rompe la descarga: devuelve la frase para el mensaje o null.
        /// </summary>
        private async Task<string> CerrarRecogidaAlDescargar(MovimientoBultoReparto bulto, Guid claveDescarga, string usuario, OrigenPeticionReparto origen)
        {
            if (bulto == null || bulto.TipoCodigo != CodigoBultoFurgoneta.NR || !bulto.Pedido.HasValue)
            {
                return null;
            }
            try
            {
                int? envioId = bulto.EnvioId;
                if (!(envioId > 0) && paradas.Notas != null)
                {
                    ResolucionCodigoNota resuelta = await paradas.Notas.Resolver(CodigoNotaEntrega.Documento(true, bulto.Pedido.Value)).ConfigureAwait(false);
                    envioId = resuelta?.EsNota == true ? resuelta.EnvioId : null;
                }
                if (!(envioId > 0))
                {
                    return null; // recogida del vendedor o imprevista: no tiene parada (se cierra con el abono)
                }
                EnviosAgencia envio = await repositorio.LeerEnvio(envioId.Value).ConfigureAwait(false);
                NotaParadaReparto nota = await NotaDe(envio?.Pedido).ConfigureAwait(false);
                if (envio?.Pedido != bulto.Pedido || !ReglasCierreSinParada.CerrarRecogidaAlDescargar(envio, nota?.EsRecogida == true))
                {
                    return null;
                }
                List<MovimientoBultoReparto> historia = await HistoriaFurgonetaEnvio(envio).ConfigureAwait(false);
                MovimientoBultoReparto recogido = historia
                    .Where(m => m.TipoCodigo == CodigoBultoFurgoneta.NR && m.Pedido == envio.Pedido && m.Tipo == TiposMovimientoBulto.RECOGIDO)
                    .OrderBy(m => m.FechaHora).ThenBy(m => m.Id).FirstOrDefault();
                string quien = recogido?.Usuario?.Trim() ?? usuario;
                ResultadoReparto<EstadoEnvioRepartoDTO> resultado = await EntregarEnvio(envio.Numero, new EntregaRepartoDTO
                {
                    ClaveIdempotencia = NucleoFurgoneta.ClaveDerivada(claveDescarga, $"RECOGIDA{envio.Numero}", TiposMovimientoBulto.ENTREGADO),
                    FechaHora = recogido?.FechaHora ?? ahora(),
                    Observaciones = "Recogida cerrada al descargar sus bultos en Algete (no se marcó «Recogido» en la parada).",
                    BultosRecogidos = NrRecogidos(historia, envio.Pedido)
                }, quien, ReglasCierreSinParada.NotaRecogidaDescargada(bulto.Codigo, NombreRepartidor(quien))).ConfigureAwait(false);
                if (resultado.Tipo != TipoResultadoReparto.Ok)
                {
                    ElmahHelper.Log(new Exception($"[Reparto propio, sugerencia 1560] La recogida {envio.Pedido} (envío {envio.Numero}) no se ha podido cerrar al descargar {bulto.Codigo}: {resultado.Mensaje}"));
                    return null;
                }
                if (resultado.Contenido?.EsNueva == true)
                {
                    ApuntarCalidad(Calidad.TiposEventoCalidad.RECOGIDA_SIN_MARCAR, usuario, envio, quien, new
                    {
                        Envio = envio.Numero,
                        Bulto = bulto.Codigo,
                        Recogido = recogido?.FechaHora,
                        RecogidoPor = quien
                    });
                    Avisar(TipoResultadoReparto.Ok, usuario, RepartoCambiadoDTO.MOTIVO_ENTREGA, origen);
                }
                return $"La recogida {envio.Pedido} queda hecha (envío {envio.Numero}): no se había marcado «Recogido» en la parada.";
            }
            catch (Exception ex)
            {
                ElmahHelper.Log(new Exception($"[Reparto propio, sugerencia 1560] No se pudo cerrar la recogida de {bulto.Codigo} al descargarla: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>Los movimientos de los bultos del envío (RP por EnvioId y, si es una nota, sus NR por Pedido). Vacía sin la furgoneta.</summary>
        private async Task<List<MovimientoBultoReparto>> HistoriaFurgonetaEnvio(EnviosAgencia envio)
        {
            if (!FurgonetaDisponible())
            {
                return new List<MovimientoBultoReparto>();
            }
            var movimientos = new List<MovimientoBultoReparto>();
            movimientos.AddRange(await paradas.Furgoneta.LeerHistoria(new ConsultaMovimientosBulto { Envios = new[] { envio.Numero } }).ConfigureAwait(false)
                ?? new List<MovimientoBultoReparto>());
            if (envio.Pedido.HasValue)
            {
                movimientos.AddRange((await paradas.Furgoneta.LeerHistoria(new ConsultaMovimientosBulto { Pedidos = new[] { envio.Pedido.Value } }).ConfigureAwait(false)
                    ?? new List<MovimientoBultoReparto>()).Where(m => m.TipoCodigo == CodigoBultoFurgoneta.NR));
            }
            return movimientos.GroupBy(m => new { m.Id, m.Codigo, m.Tipo, m.FechaHora }).Select(g => g.First()).ToList();
        }

        private static int? NrRecogidos(IEnumerable<MovimientoBultoReparto> historia, int? pedido)
        {
            int recogidos = historia.Where(m => m.TipoCodigo == CodigoBultoFurgoneta.NR && m.Pedido == pedido && m.Tipo == TiposMovimientoBulto.RECOGIDO)
                .Select(m => m.Bulto).Distinct().Count();
            return recogidos > 0 ? recogidos : (int?)null;
        }

        /// <summary>Las señales de calidad de los cierres sin parada. Nunca lanza.</summary>
        private static void ApuntarCalidad(string tipo, string usuario, EnviosAgencia envio, string imputado, object detalle)
        {
            try
            {
                Calidad.RegistroCalidad.Apuntar(tipo, usuario, envio.Empresa?.Trim(), envio.Pedido, envio.Cliente?.Trim(), envio.Contacto?.Trim(),
                    $"Envio {envio.Numero}", imputado, JsonConvert.SerializeObject(detalle));
            }
            catch (Exception)
            {
                // La señal de calidad nunca cambia el cierre
            }
        }
    }
}
