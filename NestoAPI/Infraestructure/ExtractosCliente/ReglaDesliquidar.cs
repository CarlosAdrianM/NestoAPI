using NestoAPI.Infraestructure.Cobros.EfectosLiquidados;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.ExtractosCliente
{
    /// <summary>Cuerpo de POST api/ExtractosCliente/Desliquidar (sugerencia 1714).</summary>
    public class DesliquidarRequest
    {
        public string Empresa { get; set; }
        /// <summary>Nº de orden del movimiento del extracto.</summary>
        public int Movimiento { get; set; }
        /// <summary>Nº de orden del otro movimiento de la liquidación que se deshace. Opcional si solo hay una.</summary>
        public int? Con { get; set; }
        /// <summary>True por defecto: solo dice qué se haría.</summary>
        public bool Ensayo { get; set; } = true;
    }

    /// <summary>Un movimiento del extracto, lo que hace falta para desliquidar.</summary>
    public class MovimientoDesliquidar
    {
        public int NumOrden { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public DateTime Fecha { get; set; }
        public string TipoApunte { get; set; }
        public string Documento { get; set; }
        public string Efecto { get; set; }
        public string Concepto { get; set; }
        public decimal Importe { get; set; }
        public decimal ImportePdte { get; set; }
        public int? Remesa { get; set; }
    }

    /// <summary>Una fila de LiquidacionesClientes. prdLiquidar inserta dos por liquidación: (A, B, x) y (B, A, −x).</summary>
    public class FilaLiquidacionCliente
    {
        public int NumOrden { get; set; }
        public int NumOrdenLiq { get; set; }
        public DateTime Fecha { get; set; }
        public decimal Importe { get; set; }
        public int? Asiento { get; set; }
    }

    /// <summary>Un apunte de Contabilidad de un asiento de liquidación.</summary>
    public class ApunteAsientoLiquidacion
    {
        public int Asiento { get; set; }
        public string Diario { get; set; }
        public string Cuenta { get; set; }
        public decimal Debe { get; set; }
        public decimal Haber { get; set; }
        public DateTime Fecha { get; set; }
    }

    /// <summary>Una fila de dbo.CobrosReservados que nombra alguno de los movimientos.</summary>
    public class ReservaCobroDesliquidar
    {
        public int Id { get; set; }
        public string Estado { get; set; }
        public int NumOrdenCobro { get; set; }
        public int NumOrdenEfecto { get; set; }
        public int? NumOrdenImpagado { get; set; }
        public int? NumOrdenGastos { get; set; }
    }

    /// <summary>Todo lo leído para decidir (una foto: lo que haya en la BD al leerlo).</summary>
    public class DatosDesliquidar
    {
        public string Empresa { get; set; }
        public int Movimiento { get; set; }
        /// <summary>El movimiento pedido y los de sus liquidaciones, por Nº Orden.</summary>
        public Dictionary<int, MovimientoDesliquidar> Movimientos { get; set; } = new Dictionary<int, MovimientoDesliquidar>();
        /// <summary>TODAS las filas en las que sale el movimiento pedido o cualquiera de sus parejas (en cualquiera de las dos columnas).</summary>
        public List<FilaLiquidacionCliente> Filas { get; set; } = new List<FilaLiquidacionCliente>();
        /// <summary>Todas las filas de LiquidacionesClientes de la empresa que tienen alguno de los asientos de esas liquidaciones.</summary>
        public List<FilaLiquidacionCliente> FilasDeLosAsientos { get; set; } = new List<FilaLiquidacionCliente>();
        public List<ApunteAsientoLiquidacion> Apuntes { get; set; } = new List<ApunteAsientoLiquidacion>();
        public List<ReservaCobroDesliquidar> Reservas { get; set; } = new List<ReservaCobroDesliquidar>();
        public DateTime Hoy { get; set; }
    }

    /// <summary>Una liquidación del movimiento: qué se desharía y si se puede.</summary>
    public class LiquidacionDeshacerDTO
    {
        public int Movimiento { get; set; }
        /// <summary>El otro movimiento de la liquidación.</summary>
        public int Con { get; set; }
        public string DocumentoCon { get; set; }
        public string EfectoCon { get; set; }
        public string ConceptoCon { get; set; }
        public string TipoApunteCon { get; set; }
        public DateTime? FechaCon { get; set; }
        public decimal? ImporteCon { get; set; }
        /// <summary>Fecha de la liquidación.</summary>
        public DateTime Fecha { get; set; }
        /// <summary>Lo que vuelve al pendiente del movimiento (y sale del pendiente del otro).</summary>
        public decimal Importe { get; set; }
        public decimal PendienteMovimientoAntes { get; set; }
        public decimal PendienteMovimientoDespues { get; set; }
        public decimal? PendienteConAntes { get; set; }
        public decimal? PendienteConDespues { get; set; }
        /// <summary>El asiento que prdDesliquidar borraría entero (null si la liquidación no lo tiene).</summary>
        public int? Asiento { get; set; }
        public int ApuntesAsiento { get; set; }
        /// <summary>La suma del debe del asiento.</summary>
        public decimal ImporteAsiento { get; set; }
        public DateTime? FechaAsiento { get; set; }
        public bool SePuede { get; set; }
        public List<string> Motivos { get; set; } = new List<string>();
        public string Motivo => Motivos.Count == 0 ? null : string.Join(" ", Motivos);
        /// <summary>Qué se hará, de usted.</summary>
        public string Resumen { get; set; }
        /// <summary>El Nº Orden con el que se llama a prdDesliquidar (el extremo que el procedimiento resuelve sin ambigüedad). Interno.</summary>
        [JsonIgnore]
        public int? LlamarPor { get; set; }
    }

    public class ResultadoDesliquidarDTO
    {
        public bool Ensayo { get; set; }
        public string Empresa { get; set; }
        public int Movimiento { get; set; }
        public string Documento { get; set; }
        public string Concepto { get; set; }
        public decimal Importe { get; set; }
        public decimal ImportePendiente { get; set; }
        public List<LiquidacionDeshacerDTO> Liquidaciones { get; set; } = new List<LiquidacionDeshacerDTO>();
        /// <summary>La liquidación que se deshace (o se desharía): el «Con» elegido o la única que hay. Null si hay que elegir.</summary>
        public int? Elegida { get; set; }
        public bool HayQueElegir { get; set; }
        /// <summary>True cuando, de verdad, se ha deshecho.</summary>
        public bool Hecho { get; set; }
        public string Mensaje { get; set; }
    }

    /// <summary>
    /// Sugerencia 1714 (Laura, Carlos 17/12/26): LA regla pura de «Desliquidar». prdDesliquidar recibe un solo Nº Orden y coge UNA fila de
    /// LiquidacionesClientes (la que salga) buscando primero por [Nº Orden] y, si no hay ninguna, por [Nº Orden Liq]; luego borra TODAS las
    /// filas de esa pareja y, si la fila tiene Asiento, todo el asiento. Aquí se decide, liquidación por liquidación, si se puede deshacer
    /// SIN que el procedimiento se equivoque, y por qué extremo llamarlo.
    /// </summary>
    public static class ReglaDesliquidar
    {
        public const string DIARIO_LIQUIDACIONES = "_LIQ";
        public const string TABLA_RASTRO = "LiquidacionDeshecha";

        public const string CODIGO_NO_EXISTE = "MOVIMIENTO_NO_EXISTE";
        public const string CODIGO_SIN_LIQUIDACIONES = "MOVIMIENTO_NO_LIQUIDADO";
        public const string CODIGO_HAY_QUE_ELEGIR = "DESLIQUIDAR_HAY_QUE_ELEGIR";
        public const string CODIGO_NO_LIQUIDADO_CON = "DESLIQUIDAR_NO_LIQUIDADO_CON";
        public const string CODIGO_NO_SE_PUEDE = "DESLIQUIDAR_NO_SE_PUEDE";
        public const string CODIGO_HA_CAMBIADO = "DESLIQUIDAR_HA_CAMBIADO";

        private static readonly CultureInfo ES = CultureInfo.GetCultureInfo("es-ES");

        internal static string Euros(decimal importe) => importe.ToString("N2", ES) + " €";

        /// <summary>Las liquidaciones del movimiento pedido, una por cada otro movimiento con el que está liquidado (por Nº Orden).</summary>
        public static List<LiquidacionDeshacerDTO> Analizar(DatosDesliquidar datos)
        {
            var resultado = new List<LiquidacionDeshacerDTO>();
            if (datos == null || !datos.Movimientos.TryGetValue(datos.Movimiento, out MovimientoDesliquidar movimiento))
            {
                return resultado;
            }
            int m = datos.Movimiento;
            List<FilaLiquidacionCliente> filas = datos.Filas ?? new List<FilaLiquidacionCliente>();
            IEnumerable<int> otros = filas.Where(f => f.NumOrden == m || f.NumOrdenLiq == m)
                .Select(f => f.NumOrden == m ? f.NumOrdenLiq : f.NumOrden)
                .Where(o => o != m)
                .Distinct()
                .OrderBy(o => o);
            foreach (int otro in otros)
            {
                resultado.Add(AnalizarPareja(datos, movimiento, otro, filas));
            }
            return resultado;
        }

        private static LiquidacionDeshacerDTO AnalizarPareja(DatosDesliquidar datos, MovimientoDesliquidar movimiento, int otro, List<FilaLiquidacionCliente> filas)
        {
            int m = movimiento.NumOrden;
            List<FilaLiquidacionCliente> ida = filas.Where(f => f.NumOrden == m && f.NumOrdenLiq == otro).ToList();
            List<FilaLiquidacionCliente> vuelta = filas.Where(f => f.NumOrden == otro && f.NumOrdenLiq == m).ToList();
            FilaLiquidacionCliente referencia = ida.FirstOrDefault() ?? vuelta.First();
            // Lo que vuelve al pendiente del movimiento pedido: el importe de su fila, o el de la del otro cambiado de signo.
            decimal importe = ida.Count > 0 ? ida[0].Importe : -vuelta[0].Importe;
            _ = datos.Movimientos.TryGetValue(otro, out MovimientoDesliquidar con);

            var dto = new LiquidacionDeshacerDTO
            {
                Movimiento = m,
                Con = otro,
                DocumentoCon = con?.Documento,
                EfectoCon = con?.Efecto,
                ConceptoCon = con?.Concepto,
                TipoApunteCon = con?.TipoApunte,
                FechaCon = con?.Fecha,
                ImporteCon = con?.Importe,
                Fecha = referencia.Fecha,
                Importe = importe,
                PendienteMovimientoAntes = movimiento.ImportePdte,
                PendienteMovimientoDespues = movimiento.ImportePdte + importe,
                PendienteConAntes = con?.ImportePdte,
                PendienteConDespues = con == null ? (decimal?)null : con.ImportePdte - importe,
                Asiento = referencia.Asiento
            };

            // 1. Filas repetidas: el procedimiento devolvería UN importe y borraría todas.
            if (ida.Count > 1 || vuelta.Count > 1)
            {
                dto.Motivos.Add($"La liquidación con el movimiento {otro} está apuntada más de una vez: el procedimiento devolvería un solo importe " +
                    "y borraría todas las filas. Hay que revisarla a mano; avise a Informática.");
            }
            // 2. Las dos filas de la pareja no dicen lo mismo.
            else if (ida.Count == 1 && vuelta.Count == 1 && (ida[0].Importe != -vuelta[0].Importe || ida[0].Asiento != vuelta[0].Asiento))
            {
                dto.Motivos.Add($"Las dos filas de la liquidación con el movimiento {otro} no cuadran entre sí (importe o asiento distintos). " +
                    "Hay que revisarla a mano; avise a Informática.");
            }

            // 3. El otro movimiento tiene que existir.
            if (con == null)
            {
                dto.Motivos.Add($"El movimiento {otro} ya no está en el extracto: no se puede devolver su parte.");
            }

            // 4. Efectos remesados (el procedimiento solo mira uno y deja pasar a un usuario): los dos.
            foreach (MovimientoDesliquidar mov in new[] { movimiento, con }.Where(x => x != null))
            {
                if (mov.Remesa.HasValue)
                {
                    dto.Motivos.Add($"El movimiento {mov.NumOrden} está en la remesa {mov.Remesa}: no se puede desliquidar un efecto remesado.");
                }
            }

            // 5. Cobros reservados (dbo.CobrosReservados).
            dto.Motivos.AddRange(MotivosReservas(datos.Reservas, m, otro));

            // 6. El asiento que se borraría entero.
            if (referencia.Asiento.HasValue)
            {
                int asiento = referencia.Asiento.Value;
                List<ApunteAsientoLiquidacion> apuntes = (datos.Apuntes ?? new List<ApunteAsientoLiquidacion>()).Where(a => a.Asiento == asiento).ToList();
                dto.ApuntesAsiento = apuntes.Count;
                dto.ImporteAsiento = apuntes.Sum(a => a.Debe);
                dto.FechaAsiento = apuntes.Count == 0 ? (DateTime?)null : apuntes.Min(a => a.Fecha);
                string motivoAsiento = MotivoAsiento(asiento, apuntes, importe, m, otro, datos.FilasDeLosAsientos, datos.Hoy);
                if (motivoAsiento != null)
                {
                    dto.Motivos.Add(motivoAsiento);
                }
            }

            // 7. Cómo quedarían los pendientes: ninguno se puede pasar de su importe ni cambiar de signo.
            string motivoMov = MotivoPendienteImposible(movimiento.NumOrden, dto.PendienteMovimientoDespues, movimiento.Importe);
            if (motivoMov != null)
            {
                dto.Motivos.Add(motivoMov);
            }
            if (con != null)
            {
                string motivoCon = MotivoPendienteImposible(con.NumOrden, dto.PendienteConDespues.Value, con.Importe);
                if (motivoCon != null)
                {
                    dto.Motivos.Add(motivoCon);
                }
            }

            // 8. Por qué extremo se puede llamar al procedimiento sin que coja otra liquidación.
            if (ida.Count <= 1 && vuelta.Count <= 1)
            {
                dto.LlamarPor = PuedeLlamarsePor(m, otro, filas) ? m
                    : PuedeLlamarsePor(otro, m, filas) ? otro
                    : (int?)null;
                if (dto.LlamarPor == null)
                {
                    dto.Motivos.Add($"Los dos movimientos, el {m} y el {otro}, tienen más liquidaciones y el procedimiento de desliquidar no sabe " +
                        "elegir cuál deshacer: podría deshacer otra. Desliquide antes, desde el otro movimiento, las demás liquidaciones que " +
                        "también haya que deshacer, o avise a Informática.");
                }
            }

            dto.SePuede = dto.Motivos.Count == 0;
            dto.Resumen = Resumen(dto, movimiento);
            return dto;
        }

        /// <summary>
        /// ¿prdDesliquidar llamado con <paramref name="extremo"/> resuelve exactamente la pareja (extremo, otro)? Busca primero las filas con
        /// [Nº Orden] = extremo; solo si no hay ninguna, las de [Nº Orden Liq] = extremo. Tiene que haber UNA y ser de esa pareja.
        /// </summary>
        public static bool PuedeLlamarsePor(int extremo, int otro, IEnumerable<FilaLiquidacionCliente> filas)
        {
            List<FilaLiquidacionCliente> todas = (filas ?? Enumerable.Empty<FilaLiquidacionCliente>()).ToList();
            List<FilaLiquidacionCliente> porOrden = todas.Where(f => f.NumOrden == extremo).ToList();
            if (porOrden.Count > 0)
            {
                return porOrden.Count == 1 && porOrden[0].NumOrdenLiq == otro;
            }
            List<FilaLiquidacionCliente> porOrdenLiq = todas.Where(f => f.NumOrdenLiq == extremo).ToList();
            return porOrdenLiq.Count == 1 && porOrdenLiq[0].NumOrden == otro;
        }

        /// <summary>
        /// El asiento que prdDesliquidar borra entero solo se puede borrar si es SOLO de esta liquidación y del ejercicio en curso. Criterio
        /// (lo que deja prdLiquidar: dos apuntes en el diario _LIQ por el importe liquidado):
        /// <list type="bullet">
        /// <item>todos sus apuntes del diario _LIQ, como mucho dos, y cada uno por el importe de la liquidación (debe o haber);</item>
        /// <item>ninguna OTRA liquidación (otra pareja) apunta a ese asiento;</item>
        /// <item>sus apuntes son del año de hoy (un ejercicio anterior está cerrado).</item>
        /// </list>
        /// Si el asiento ya no está en Contabilidad, no se borra nada y se puede seguir.
        /// </summary>
        public static string MotivoAsiento(int asiento, IList<ApunteAsientoLiquidacion> apuntes, decimal importe, int m, int otro,
            IEnumerable<FilaLiquidacionCliente> filasDeLosAsientos, DateTime hoy)
        {
            bool esDeLaPareja(FilaLiquidacionCliente f) => (f.NumOrden == m && f.NumOrdenLiq == otro) || (f.NumOrden == otro && f.NumOrdenLiq == m);
            List<FilaLiquidacionCliente> otras = (filasDeLosAsientos ?? Enumerable.Empty<FilaLiquidacionCliente>())
                .Where(f => f.Asiento == asiento && !esDeLaPareja(f)).ToList();
            if (otras.Count > 0)
            {
                string cuales = string.Join(", ", otras.Select(f => Math.Min(f.NumOrden, f.NumOrdenLiq) + "-" + Math.Max(f.NumOrden, f.NumOrdenLiq)).Distinct().Take(5));
                return $"El asiento {asiento} también es de otras liquidaciones ({cuales}): el procedimiento lo borraría entero. Hay que deshacerla a mano; avise a Administración.";
            }
            if (apuntes == null || apuntes.Count == 0)
            {
                return null;
            }
            decimal absoluto = Math.Abs(importe);
            bool soloDeLaLiquidacion = apuntes.Count <= 2
                && apuntes.All(a => string.Equals(a.Diario?.Trim(), DIARIO_LIQUIDACIONES, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs(a.Debe - a.Haber) == absoluto);
            if (!soloDeLaLiquidacion)
            {
                return $"El asiento {asiento} tiene {apuntes.Count} apuntes y no todos son de esta liquidación (diario {DIARIO_LIQUIDACIONES} por {Euros(absoluto)}): " +
                    "el procedimiento lo borraría entero. Hay que deshacerla a mano; avise a Administración.";
            }
            List<int> ejercicios = apuntes.Select(a => a.Fecha.Year).Where(a => a != hoy.Year).Distinct().OrderBy(a => a).ToList();
            if (ejercicios.Count > 0)
            {
                return $"El asiento {asiento} es del ejercicio {string.Join(", ", ejercicios)}, que ya está cerrado: no se puede borrar. " +
                    "Hay que deshacerla con un asiento nuevo; avise a Administración.";
            }
            return null;
        }

        /// <summary>
        /// Lo de los cobros reservados (Cajas, «pago de un efecto ya liquidado»): una reserva VIVA da por hecho que su efecto sigue liquidado y
        /// que su cobro no está liquidado con nada; y una reserva ya liquidada la cerró la liquidación del cobro con el impagado o sus gastos.
        /// Desliquidar cualquiera de esas dejaría la reserva diciendo algo que ya no es verdad.
        /// </summary>
        public static List<string> MotivosReservas(IEnumerable<ReservaCobroDesliquidar> reservas, int m, int otro)
        {
            var motivos = new List<string>();
            foreach (ReservaCobroDesliquidar r in reservas ?? Enumerable.Empty<ReservaCobroDesliquidar>())
            {
                string estado = r.Estado?.Trim();
                bool viva = ReglasEfectosLiquidados.ESTADOS_VIVOS.Any(e => string.Equals(e, estado, StringComparison.OrdinalIgnoreCase));
                if (viva && (r.NumOrdenEfecto == m || r.NumOrdenEfecto == otro || r.NumOrdenCobro == m || r.NumOrdenCobro == otro))
                {
                    int cual = r.NumOrdenEfecto == m || r.NumOrdenCobro == m ? m : otro;
                    motivos.Add($"El movimiento {cual} tiene un cobro reservado vivo (reserva {r.Id}, cobro {r.NumOrdenCobro} para el efecto {r.NumOrdenEfecto}): " +
                        "si se desliquida, la reserva quedaría descolgada. Pida antes a Administración que la libere.");
                    continue;
                }
                bool liquidada = string.Equals(estado, ReglasEfectosLiquidados.ESTADO_LIQUIDADO, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(estado, ReglasEfectosLiquidados.ESTADO_LIQUIDADO_EN_PARTE, StringComparison.OrdinalIgnoreCase);
                bool esSuLiquidacion = (r.NumOrdenCobro == m && (r.NumOrdenImpagado == otro || r.NumOrdenGastos == otro))
                    || (r.NumOrdenCobro == otro && (r.NumOrdenImpagado == m || r.NumOrdenGastos == m));
                if (liquidada && esSuLiquidacion)
                {
                    motivos.Add($"Esta liquidación cerró el cobro reservado {r.Id} al llegar la devolución: si se deshace, la reserva seguiría como " +
                        "«liquidada». Pídaselo a Administración.");
                }
            }
            return motivos;
        }

        /// <summary>Un pendiente imposible: más que su importe en valor absoluto o con el signo cambiado.</summary>
        public static bool PendienteImposible(decimal pendiente, decimal importe)
        {
            if (pendiente == 0)
            {
                return false;
            }
            if (importe == 0)
            {
                return true;
            }
            return Math.Sign(pendiente) != Math.Sign(importe) || Math.Abs(pendiente) > Math.Abs(importe);
        }

        private static string MotivoPendienteImposible(int numOrden, decimal pendienteDespues, decimal importe)
            => PendienteImposible(pendienteDespues, importe)
                ? $"El movimiento {numOrden} quedaría con {Euros(pendienteDespues)} pendientes y su importe es {Euros(importe)}: no cuadra " +
                  "(¿se ha cambiado o liquidado de otra forma después?). Revíselo antes de desliquidar."
                : null;

        private static string Resumen(LiquidacionDeshacerDTO dto, MovimientoDesliquidar movimiento)
        {
            string documentoCon = string.IsNullOrWhiteSpace(dto.DocumentoCon) ? string.Empty : $" ({dto.DocumentoCon.Trim()})";
            string texto = $"Se deshará la liquidación del {dto.Fecha:dd/MM/yyyy} entre el movimiento {dto.Movimiento}" +
                $"{(string.IsNullOrWhiteSpace(movimiento.Documento) ? string.Empty : $" ({movimiento.Documento.Trim()})")} y el {dto.Con}{documentoCon}: " +
                $"el {dto.Movimiento} pasará de {Euros(dto.PendienteMovimientoAntes)} a {Euros(dto.PendienteMovimientoDespues)} pendientes";
            texto += dto.PendienteConAntes.HasValue
                ? $" y el {dto.Con} de {Euros(dto.PendienteConAntes.Value)} a {Euros(dto.PendienteConDespues.Value)}."
                : ".";
            if (dto.Asiento.HasValue)
            {
                texto += dto.ApuntesAsiento > 0
                    ? $" Se borrará el asiento {dto.Asiento} de Contabilidad ({dto.ApuntesAsiento} apuntes por {Euros(dto.ImporteAsiento)})."
                    : $" El asiento {dto.Asiento} de la liquidación ya no está en Contabilidad: no se borra nada.";
            }
            return texto;
        }

        /// <summary>
        /// Qué liquidación se deshace: la de <paramref name="con"/> o, sin él, la única que haya. Devuelve null y el código y el mensaje si
        /// no se puede elegir.
        /// </summary>
        public static LiquidacionDeshacerDTO Elegir(int movimiento, IList<LiquidacionDeshacerDTO> liquidaciones, int? con, out string codigo, out string mensaje)
        {
            codigo = null;
            mensaje = null;
            if (liquidaciones == null || liquidaciones.Count == 0)
            {
                codigo = CODIGO_SIN_LIQUIDACIONES;
                mensaje = MensajeSinLiquidaciones(movimiento);
                return null;
            }
            if (con.HasValue)
            {
                LiquidacionDeshacerDTO elegida = liquidaciones.FirstOrDefault(l => l.Con == con.Value);
                if (elegida == null)
                {
                    codigo = CODIGO_NO_LIQUIDADO_CON;
                    mensaje = $"El movimiento {movimiento} no está liquidado con el {con.Value}.";
                }
                return elegida;
            }
            if (liquidaciones.Count == 1)
            {
                return liquidaciones[0];
            }
            codigo = CODIGO_HAY_QUE_ELEGIR;
            mensaje = $"El movimiento {movimiento} está liquidado con {liquidaciones.Count} movimientos ({string.Join(", ", liquidaciones.Select(l => l.Con))}): " +
                "elija cuál quiere deshacer.";
            return null;
        }

        public static string MensajeSinLiquidaciones(int movimiento)
            => $"El movimiento {movimiento} no está liquidado con ningún otro: no hay nada que deshacer.";

        /// <summary>
        /// ¿Lo leído DENTRO de la transacción es lo mismo que se enseñó? Si otra persona liquidó, desliquidó o cambió algo en medio, no se hace.
        /// </summary>
        public static bool MismaLiquidacion(LiquidacionDeshacerDTO antes, LiquidacionDeshacerDTO ahora)
            => antes != null && ahora != null && antes.Con == ahora.Con && antes.Importe == ahora.Importe
                && antes.PendienteMovimientoAntes == ahora.PendienteMovimientoAntes && antes.PendienteConAntes == ahora.PendienteConAntes
                && antes.Asiento == ahora.Asiento;

        /// <summary>
        /// La postcondición (dentro de la transacción, tras el procedimiento): la pareja ya no está en LiquidacionesClientes, los dos pendientes
        /// han cambiado EXACTAMENTE en el importe y ninguno se pasa de su importe ni cambia de signo. Null si todo cuadra; si no, el motivo.
        /// </summary>
        public static string MotivoPostcondicion(LiquidacionDeshacerDTO hecha, int filasQueQuedan, MovimientoDesliquidar movimientoDespues,
            MovimientoDesliquidar conDespues)
        {
            if (filasQueQuedan > 0)
            {
                return $"la liquidación entre el {hecha.Movimiento} y el {hecha.Con} sigue en LiquidacionesClientes ({filasQueQuedan} filas).";
            }
            if (movimientoDespues == null || conDespues == null)
            {
                return $"no se encuentra el movimiento {(movimientoDespues == null ? hecha.Movimiento : hecha.Con)} después de desliquidar.";
            }
            if (movimientoDespues.ImportePdte != hecha.PendienteMovimientoDespues)
            {
                return $"el movimiento {hecha.Movimiento} ha quedado con {Euros(movimientoDespues.ImportePdte)} pendientes en vez de {Euros(hecha.PendienteMovimientoDespues)}.";
            }
            if (conDespues.ImportePdte != hecha.PendienteConDespues)
            {
                return $"el movimiento {hecha.Con} ha quedado con {Euros(conDespues.ImportePdte)} pendientes en vez de {Euros(hecha.PendienteConDespues ?? 0)}.";
            }
            if (PendienteImposible(movimientoDespues.ImportePdte, movimientoDespues.Importe))
            {
                return $"el movimiento {hecha.Movimiento} quedaría con {Euros(movimientoDespues.ImportePdte)} pendientes y su importe es {Euros(movimientoDespues.Importe)}.";
            }
            if (PendienteImposible(conDespues.ImportePdte, conDespues.Importe))
            {
                return $"el movimiento {hecha.Con} quedaría con {Euros(conDespues.ImportePdte)} pendientes y su importe es {Euros(conDespues.Importe)}.";
            }
            return null;
        }
    }
}
