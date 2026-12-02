using NestoAPI.Models.Remesas;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Remesas.ModeloImpagados
{
    /// <summary>Un efecto con sus rasgos y su predicción (lo que da <see cref="CalculoRiesgoImpagos"/>).</summary>
    public class RiesgoEfectoImpago
    {
        public ReciboGirado Efecto { get; set; }
        public RasgosImpago Rasgos { get; set; }
        public PrediccionRiesgoImpago Prediccion { get; set; }
    }

    /// <summary>
    /// NestoAPI#896 (27/11/26): EL NÚCLEO COMÚN de la predicción de una lista de efectos, venga de donde venga: los de una remesa ya
    /// creada (<see cref="SombraImpagosRemesa"/>) o los candidatos a la que se va a crear (<see cref="CandidatosRiesgoImpagos"/>). Lee la
    /// historia de SUS clientes (por tandas, en el repositorio) y el nivel general, enlaza los impagados, saca los rasgos de cada efecto el
    /// día de SU <see cref="ReciboGirado.FechaGiro"/> y predice (modelo + calibración, regla y motivos). Solo lee.
    /// </summary>
    public static class CalculoRiesgoImpagos
    {
        /// <param name="hoy">Hoy: de él salen los años de historia que se leen y el nivel general.</param>
        public static List<RiesgoEfectoImpago> Calcular(IRepositorioModeloImpagos repositorio, IPredictorImpagos predictor, string empresa,
            IReadOnlyList<ReciboGirado> efectos, DateTime hoy)
        {
            var resultado = new List<RiesgoEfectoImpago>();
            if (efectos == null || efectos.Count == 0)
            {
                return resultado;
            }
            DateTime dia = hoy.Date;
            DateTime desde = dia.AddYears(-ModeloImpagosRemesasJobsService.ANIOS_HISTORICO);
            HistoricoImpagos historia = repositorio.LeerHistorialClientes(empresa, efectos.Select(e => e.Cliente).ToList(), desde);
            _ = EnlazadorImpagados.Enlazar(historia.Recibos, historia.Impagados);
            NivelGeneralImpagos general = repositorio.LeerNivelGeneral(dia);
            ILookup<string, ReciboGirado> porCliente = historia.Recibos.ToLookup(r => r.ClaveCliente);

            // El día del giro es el de cada efecto: el de la remesa (hoy, si se apunta al crearla) o hoy para un candidato. Los rasgos
            // solo miran lo girado ANTES de ese día, así que el propio efecto (girado hoy o sin girar aún) nunca cuenta como historia.
            List<RasgosImpago> rasgos = efectos.Select(e => ConstructorRasgosImpagos.Rasgos(e, e.FechaGiro, porCliente[e.ClaveCliente], general)).ToList();
            List<PrediccionRiesgoImpago> predicciones = predictor.Predecir(rasgos);
            for (int i = 0; i < efectos.Count && i < predicciones.Count; i++)
            {
                resultado.Add(new RiesgoEfectoImpago { Efecto = efectos[i], Rasgos = rasgos[i], Prediccion = predicciones[i] });
            }
            return resultado;
        }
    }

    /// <summary>Un efecto candidato con su riesgo (GET api/Remesas/ModeloImpagados/Candidatos).</summary>
    public class EfectoRiesgoImpagoDTO
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        /// <summary>Lo que se giraría (el importe pendiente del candidato).</summary>
        public decimal Importe { get; set; }
        public DateTime? FechaVto { get; set; }
        public int NumOrden { get; set; }
        /// <summary>Si EfectosCandidatos lo deja preseleccionado (entraría en la remesa); si no, <see cref="MotivoRetencion"/>.</summary>
        public bool Preseleccionado { get; set; }
        public string MotivoRetencion { get; set; }
        /// <summary>La del modelo; sin modelo, la de la regla; null sin ninguno.</summary>
        public double? Probabilidad { get; set; }
        public double? ProbabilidadRegla { get; set; }
        public string Tramo { get; set; }
        public List<string> Motivos { get; set; } = new List<string>();
        /// <summary>01/12/26 (<see cref="ReglaAccionImpago"/>): "Llamar", "WhatsApp" o "Correo"; null sin modelo.</summary>
        public string Accion { get; set; }
        /// <summary>El texto de la acción, de usted, para enseñarlo tal cual; null sin modelo.</summary>
        public string TextoAccion { get; set; }
        /// <summary>Solo cuando se llama por el importe («recibo de 1.384,12 € con un 11,6 % de riesgo»); si no, null.</summary>
        public string MotivoAccion { get; set; }
        /// <summary>Probabilidad × importe, a céntimos; null sin modelo.</summary>
        public decimal? ImporteEnRiesgo { get; set; }
        /// <summary>
        /// 02/12/26 (<see cref="ReglaControlImpago"/>): su cliente está en el grupo de control este mes y este recibo, que saldría
        /// <see cref="AccionSinControl"/>, se deja con el correo de siempre (<see cref="Accion"/> = "Correo").
        /// </summary>
        public bool GrupoControl { get; set; }
        /// <summary>02/12/26: lo que saldría sin el grupo de control ("Llamar" o "WhatsApp"); null si no está en control.</summary>
        public string AccionSinControl { get; set; }
        /// <summary>02/12/26: la ÚLTIMA gestión apuntada de este recibo (POST …/Gestiones); null si no hay (o sin el script Issue896g).</summary>
        public GestionImpagoDTO Gestion { get; set; }
        /// <summary>02/12/26: cuántas gestiones tiene apuntadas este recibo.</summary>
        public int Gestiones { get; set; }
    }

    public class TotalRiesgoImpagosDTO
    {
        public int Recibos { get; set; }
        public decimal Importe { get; set; }
        /// <summary>Suma de las probabilidades (2 decimales); null sin probabilidades.</summary>
        public double? DevolucionesEsperadas { get; set; }
        /// <summary>Suma de importe × probabilidad (2 decimales); null sin probabilidades.</summary>
        public decimal? ImporteEnRiesgo { get; set; }
        /// <summary>01/12/26: recibos de «Llamar» (0 sin modelo).</summary>
        public int Llamadas { get; set; }
        /// <summary>01/12/26: recibos de «WhatsApp» (0 sin modelo).</summary>
        public int WhatsApps { get; set; }
        /// <summary>01/12/26: suma de importe × probabilidad de los de llamar (2 decimales, como <see cref="ImporteEnRiesgo"/>); 0 sin modelo.</summary>
        public decimal ImporteEnRiesgoLlamadas { get; set; }
        /// <summary>02/12/26: recibos que salían «Llamar» o «WhatsApp» y se quedan con el correo por el grupo de control (0 sin modelo).</summary>
        public int Control { get; set; }
    }

    public class TramoRiesgoImpagosDTO
    {
        public string Tramo { get; set; }
        public int Recibos { get; set; }
        public decimal Importe { get; set; }
        public double DevolucionesEsperadas { get; set; }
    }

    /// <summary>Respuesta de GET api/Remesas/ModeloImpagados/Candidatos.</summary>
    public class CandidatosRiesgoImpagosDTO
    {
        public DateTime Fecha { get; set; }
        public string VersionModelo { get; set; }
        public bool ConModelo { get; set; }
        public string Mensaje { get; set; }
        public TotalRiesgoImpagosDTO Total { get; set; } = new TotalRiesgoImpagosDTO();
        public List<TramoRiesgoImpagosDTO> Tramos { get; set; } = new List<TramoRiesgoImpagosDTO>();
        public List<EfectoRiesgoImpagoDTO> Efectos { get; set; } = new List<EfectoRiesgoImpagoDTO>();
        /// <summary>01/12/26: los umbrales de <see cref="ReglaAccionImpago"/>, para que la pantalla diga los números sin copiarlos.</summary>
        public UmbralesAccionImpagoDTO Umbrales { get; set; } = new UmbralesAccionImpagoDTO();
        /// <summary>02/12/26: los canales y resultados de una gestión (<see cref="ReglaGestionImpago"/>), para que la pantalla no copie textos.</summary>
        public OpcionesGestionImpagoDTO OpcionesGestion { get; set; } = ReglaGestionImpago.Opciones();
    }

    /// <summary>
    /// NestoAPI#896 (27/11/26): el riesgo de los candidatos a remesa ANTES de girar, para Dirección. Lo mismo que apuntaría la sombra si
    /// la remesa se creara hoy (día del giro = hoy), con el núcleo común <see cref="CalculoRiesgoImpagos"/>. Solo lee: no apunta nada.
    /// </summary>
    public static class CandidatosRiesgoImpagos
    {
        public const string MENSAJE_SIN_MODELO = "Todavía no hay regla ni modelo de impagados guardados: hay que entrenar una vez (POST api/Remesas/ModeloImpagados/Entrenar).";
        public const string MENSAJE_SOLO_REGLA = "No hay modelo guardado (o no ha podido predecir): la probabilidad es la de la regla.";

        /// <param name="controlPorcentaje">02/12/26: el porcentaje del grupo de control (0 = sin control).</param>
        /// <param name="gestiones">02/12/26: las gestiones apuntadas por Nº de orden (null o vacío = ninguna).</param>
        public static CandidatosRiesgoImpagosDTO Construir(IRepositorioModeloImpagos repositorio, IPredictorImpagos predictor, string empresa,
            IReadOnlyList<EfectoCandidatoDTO> candidatos, DateTime ahora, int controlPorcentaje = 0,
            IReadOnlyDictionary<int, ResumenGestionesImpago> gestiones = null)
        {
            string empresaLimpia = (empresa ?? string.Empty).Trim();
            DateTime hoy = ahora.Date;
            List<EfectoCandidatoDTO> lista = (candidatos ?? new List<EfectoCandidatoDTO>()).Where(c => c != null).ToList();
            if (!predictor.HayAlgo)
            {
                return Armar(ahora, empresaLimpia, lista, new Dictionary<int, RiesgoEfectoImpago>(), MENSAJE_SIN_MODELO, controlPorcentaje, gestiones);
            }
            Dictionary<int, ReciboGirado> cartera = repositorio.LeerEfectosCartera(empresaLimpia, lista.Select(c => c.Id).ToList())
                .GroupBy(r => r.NumOrden).ToDictionary(g => g.Key, g => g.First());
            List<ReciboGirado> efectos = lista.Select(c => cartera.TryGetValue(c.Id, out ReciboGirado r) ? r : DesdeCandidato(empresaLimpia, c)).ToList();
            foreach (ReciboGirado e in efectos)
            {
                ComoSiSeGiraraHoy(e, hoy);
            }
            Dictionary<int, RiesgoEfectoImpago> riesgos = CalculoRiesgoImpagos.Calcular(repositorio, predictor, empresaLimpia, efectos, hoy)
                .GroupBy(r => r.Efecto.NumOrden).ToDictionary(g => g.Key, g => g.First());
            return Armar(ahora, empresaLimpia, lista, riesgos, null, controlPorcentaje, gestiones);
        }

        /// <summary>
        /// El efecto tal como estaría en la remesa creada hoy: el día del giro es el de la remesa (<see cref="ReglaFechaGiro"/> con hoy) y
        /// aún no tiene remesa. La historia del cliente no lo trae (no está girado), así que «recibos en 45 días» y «regiro» salen de lo
        /// girado ANTES, igual que en la sombra (que lo excluye por ser del mismo día).
        /// </summary>
        internal static void ComoSiSeGiraraHoy(ReciboGirado efecto, DateTime hoy)
        {
            efecto.FechaGiro = ReglaFechaGiro.Calcular(efecto.FechaFactura, efecto.FechaVto, hoy.Date);
            efecto.Remesa = null;
            efecto.FechaImpago = null;
            efecto.MotivoImpago = null;
        }

        /// <summary>Si la cartera no lo devolviera (no debería), lo que se sabe del candidato: sin vendedor, forma de venta ni entidad.</summary>
        private static ReciboGirado DesdeCandidato(string empresa, EfectoCandidatoDTO c) => new ReciboGirado
        {
            Empresa = empresa,
            NumOrden = c.Id,
            Cliente = c.Cliente?.Trim(),
            Contacto = c.Contacto?.Trim(),
            FechaFactura = c.Fecha.Date,
            FechaVto = c.Vencimiento?.Date,
            Documento = c.Documento?.Trim(),
            Efecto = c.Efecto?.Trim(),
            Importe = (double)c.ImportePendiente,
            Ccc = c.Ccc?.Trim()
        };

        /// <summary>PURA: tramos, totales y orden (de mayor a menor probabilidad).</summary>
        internal static CandidatosRiesgoImpagosDTO Armar(DateTime ahora, string empresa, IReadOnlyList<EfectoCandidatoDTO> candidatos,
            IReadOnlyDictionary<int, RiesgoEfectoImpago> riesgos, string mensaje, int controlPorcentaje = 0,
            IReadOnlyDictionary<int, ResumenGestionesImpago> gestiones = null)
        {
            var dto = new CandidatosRiesgoImpagosDTO { Fecha = ahora, Mensaje = mensaje };
            dto.Umbrales.ControlPorcentaje = Math.Max(0, controlPorcentaje);
            foreach (EfectoCandidatoDTO c in candidatos)
            {
                _ = riesgos.TryGetValue(c.Id, out RiesgoEfectoImpago riesgo);
                ResumenGestionesImpago gestion = null;
                _ = gestiones?.TryGetValue(c.Id, out gestion);
                PrediccionRiesgoImpago p = riesgo?.Prediccion;
                double? probabilidad = Redondear(p?.Probabilidad ?? p?.ProbabilidadRegla);
                dto.Efectos.Add(new EfectoRiesgoImpagoDTO
                {
                    Empresa = (riesgo?.Efecto?.Empresa ?? empresa)?.Trim(),
                    Cliente = c.Cliente?.Trim(),
                    Contacto = c.Contacto?.Trim(),
                    Nombre = string.IsNullOrWhiteSpace(riesgo?.Efecto?.Nombre) ? null : riesgo.Efecto.Nombre.Trim(),
                    Documento = c.Documento?.Trim(),
                    Efecto = c.Efecto?.Trim(),
                    Importe = c.ImportePendiente,
                    FechaVto = c.Vencimiento,
                    NumOrden = c.Id,
                    Preseleccionado = c.Preseleccionado,
                    MotivoRetencion = c.Motivo?.Trim(),
                    Probabilidad = probabilidad,
                    ProbabilidadRegla = Redondear(p?.ProbabilidadRegla),
                    Tramo = probabilidad.HasValue ? NombreTramo(probabilidad.Value) : null,
                    Motivos = p?.Motivos?.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList() ?? new List<string>(),
                    Gestion = gestion?.Ultima,
                    Gestiones = gestion?.Numero ?? 0
                });
            }
            dto.VersionModelo = riesgos.Values.Select(r => r.Prediccion?.VersionModelo).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
            dto.ConModelo = riesgos.Values.Any(r => r.Prediccion?.Probabilidad.HasValue == true);
            if (!dto.ConModelo)
            {
                dto.VersionModelo = null;
                if (dto.Mensaje == null && riesgos.Count > 0)
                {
                    dto.Mensaje = MENSAJE_SOLO_REGLA;
                }
            }
            dto.Efectos = dto.Efectos.OrderByDescending(e => e.Probabilidad ?? -1).ThenByDescending(e => e.Importe).ThenBy(e => e.NumOrden).ToList();

            List<EfectoRiesgoImpagoDTO> conProbabilidad = dto.Efectos.Where(e => e.Probabilidad.HasValue).ToList();
            dto.Total.Recibos = dto.Efectos.Count;
            dto.Total.Importe = dto.Efectos.Sum(e => e.Importe);
            if (conProbabilidad.Count > 0)
            {
                dto.Total.DevolucionesEsperadas = Math.Round(conProbabilidad.Sum(e => e.Probabilidad.Value), 2, MidpointRounding.AwayFromZero);
                dto.Total.ImporteEnRiesgo = Math.Round(conProbabilidad.Sum(e => e.Importe * (decimal)e.Probabilidad.Value), 2, MidpointRounding.AwayFromZero);
                foreach (string nombre in CalculoMetricasImpagos.NombresTramos)
                {
                    List<EfectoRiesgoImpagoDTO> grupo = conProbabilidad.Where(e => e.Tramo == nombre).ToList();
                    dto.Tramos.Add(new TramoRiesgoImpagosDTO
                    {
                        Tramo = nombre,
                        Recibos = grupo.Count,
                        Importe = grupo.Sum(e => e.Importe),
                        DevolucionesEsperadas = Math.Round(grupo.Sum(e => e.Probabilidad.Value), 2, MidpointRounding.AwayFromZero)
                    });
                }
            }
            PonerAcciones(dto, empresa, ahora.Date, controlPorcentaje);
            return dto;
        }

        /// <summary>
        /// 01/12/26: qué hacer con cada recibo (<see cref="ReglaAccionImpago"/>) y sus recuentos. Solo con modelo: con la regla sola (o
        /// sin nada) no hay acciones y los recuentos se quedan a 0.
        /// 02/12/26: después, el grupo de control por CLIENTE (<see cref="ReglaControlImpago"/>): si alguno de sus recibos sale «Llamar» o
        /// «WhatsApp», sus recibos candidatos suman menos de <see cref="ReglaAccionImpago.IMPORTE_GRANDE"/> y le toca en el sorteo del mes,
        /// esos recibos se quedan con el correo de siempre. Los recuentos son de las acciones FINALES; probabilidad, tramo, importe en
        /// riesgo y orden no cambian.
        /// </summary>
        private static void PonerAcciones(CandidatosRiesgoImpagosDTO dto, string empresa, DateTime hoy, int controlPorcentaje)
        {
            if (!dto.ConModelo)
            {
                return;
            }
            foreach (EfectoRiesgoImpagoDTO e in dto.Efectos.Where(x => x.Probabilidad.HasValue))
            {
                double p = e.Probabilidad.Value;
                AccionImpago accion = ReglaAccionImpago.Decidir(p, e.Importe);
                e.Accion = accion.ToString();
                e.TextoAccion = ReglaAccionImpago.Texto(accion);
                e.MotivoAccion = ReglaAccionImpago.Motivo(p, e.Importe);
                e.ImporteEnRiesgo = ReglaAccionImpago.ImporteEnRiesgo(p, e.Importe);
            }
            PonerControl(dto, empresa, hoy, controlPorcentaje);

            decimal riesgoLlamadas = 0m;
            foreach (EfectoRiesgoImpagoDTO e in dto.Efectos.Where(x => x.Probabilidad.HasValue))
            {
                if (e.Accion == AccionImpago.Llamar.ToString())
                {
                    dto.Total.Llamadas++;
                    riesgoLlamadas += e.Importe * (decimal)e.Probabilidad.Value;
                }
                else if (e.Accion == AccionImpago.WhatsApp.ToString())
                {
                    dto.Total.WhatsApps++;
                }
                if (e.GrupoControl)
                {
                    dto.Total.Control++;
                }
            }
            dto.Total.ImporteEnRiesgoLlamadas = Math.Round(riesgoLlamadas, 2, MidpointRounding.AwayFromZero);
        }

        private static void PonerControl(CandidatosRiesgoImpagosDTO dto, string empresa, DateTime hoy, int controlPorcentaje)
        {
            if (controlPorcentaje <= 0)
            {
                return;
            }
            foreach (IGrouping<string, EfectoRiesgoImpagoDTO> cliente in dto.Efectos.GroupBy(e => (e.Cliente ?? string.Empty).Trim(), StringComparer.OrdinalIgnoreCase))
            {
                List<AccionImpago?> acciones = cliente.Select(e => AccionDe(e.Accion)).ToList();
                string empresaCliente = cliente.Select(e => e.Empresa).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? empresa;
                if (!ReglaControlImpago.ClienteEnControl(empresaCliente, cliente.Key, hoy, controlPorcentaje, acciones, cliente.Sum(e => e.Importe)))
                {
                    continue;
                }
                foreach (EfectoRiesgoImpagoDTO e in cliente.Where(x => ReglaControlImpago.SeGestiona(AccionDe(x.Accion))))
                {
                    e.AccionSinControl = e.Accion;
                    e.Accion = AccionImpago.Correo.ToString();
                    e.GrupoControl = true;
                    e.TextoAccion = ReglaControlImpago.TEXTO_ACCION_CONTROL;
                    e.MotivoAccion = ReglaControlImpago.MOTIVO_ACCION_CONTROL;
                }
            }
        }

        private static AccionImpago? AccionDe(string accion) =>
            accion != null && Enum.TryParse(accion, out AccionImpago a) ? a : (AccionImpago?)null;

        /// <summary>El tramo de <see cref="CalculoMetricasImpagos"/> (los mismos cuatro límites) en que cae una probabilidad.</summary>
        internal static string NombreTramo(double probabilidad)
        {
            for (int i = 0; i < CalculoMetricasImpagos.NombresTramos.Length; i++)
            {
                if (probabilidad >= CalculoMetricasImpagos.LimitesTramos[i] && probabilidad < CalculoMetricasImpagos.LimitesTramos[i + 1])
                {
                    return CalculoMetricasImpagos.NombresTramos[i];
                }
            }
            return probabilidad < 0 ? CalculoMetricasImpagos.NombresTramos[0] : CalculoMetricasImpagos.NombresTramos[CalculoMetricasImpagos.NombresTramos.Length - 1];
        }

        private static double? Redondear(double? p) => p.HasValue ? Math.Round(p.Value, 6) : (double?)null;
    }
}
