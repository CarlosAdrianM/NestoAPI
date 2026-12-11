using NestoAPI.Infraestructure.Eventos;
using System;
using System.Configuration;
using System.Data.SqlClient;
using System.Transactions;

namespace NestoAPI.Infraestructure.Club
{
    // ------------------------------------------------------------------------------------------------------------------
    // NestoAPI#918, reserva de cursos de las Platino (Carlos 10/12/26): «no paga nada, el curso le sale GRATIS y sin cupón; pierde el
    // derecho a la tercera falta». Al inscribirse en un evento de pago, una Platino con beneficios entra como la gratuita (Inscrita,
    // modalidad Gratuita: ni señal, ni enlace, ni factura, ni cupón) y se apunta el beneficio ReservaCursos con la inscripción de
    // referencia. Las faltas se cuentan con esas mismas filas: inscripciones con el beneficio que acabaron en «No asistió» (la lista de
    // asistencia de #908). APAGADA por tres llaves: Club.Activo y Club.FechaVigor (dentro de NivelVigente) y Club.ReservaCursos (la suya).
    // Documentación en docs/claude/club-oro-platino.md, sección «Reserva de cursos de las Platino».
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Lo que decide la regla para una inscripción.</summary>
    public class DecisionReservaCursosClub
    {
        /// <summary>True: entra sin señal, gratis y sin cupón.</summary>
        public bool Aplica { get; set; }
        /// <summary>True si es Platino con beneficios pero ya ha perdido el derecho por las faltas (para avisar a quien la inscribe).</summary>
        public bool DerechoPerdido { get; set; }
        public NivelClub Nivel { get; set; }
        public string Titular { get; set; }
        public int Faltas { get; set; }
        /// <summary>Por qué sí o por qué no (de usted).</summary>
        public string Motivo { get; set; }

        public static DecisionReservaCursosClub No(string motivo) => new DecisionReservaCursosClub { Motivo = motivo };
    }

    /// <summary>La regla pura: quién reserva un curso de pago sin adelantar la señal.</summary>
    public static class ReglaReservaCursosClub
    {
        /// <summary>«A la tercera falta pierde el derecho»: con 3 faltas ya no reserva así.</summary>
        public const int FALTAS_PIERDE_DERECHO = 3;

        public const string MOTIVO_APAGADA = "La reserva de cursos del club está apagada (ParametrosUsuario «(defecto)» Club.ReservaCursos distinto de «1»).";
        public const string MOTIVO_NO_PLATINO = "La reserva de cursos sin señal es solo para las clientas Platino.";
        public const string MOTIVO_SIN_FALTAS = "No se han podido contar las faltas: se reserva como siempre, con señal.";

        /// <param name="faltas">Inscripciones reservadas con el club en las que no vino; null si no se han podido contar.</param>
        public static DecisionReservaCursosClub Decidir(bool encendida, NivelVigenteClub nivel, int? faltas)
        {
            if (!encendida)
            {
                return DecisionReservaCursosClub.No(MOTIVO_APAGADA);
            }
            if (nivel == null || !nivel.ConBeneficios)
            {
                return DecisionReservaCursosClub.No(nivel?.Motivo ?? "No es miembro del club Oro y Platino.");
            }
            if (nivel.Nivel != NivelClub.Platino)
            {
                return new DecisionReservaCursosClub { Nivel = nivel.Nivel, Titular = nivel.Titular, Motivo = MOTIVO_NO_PLATINO };
            }
            if (!faltas.HasValue)
            {
                return new DecisionReservaCursosClub { Nivel = nivel.Nivel, Titular = nivel.Titular, Motivo = MOTIVO_SIN_FALTAS };
            }
            if (faltas.Value >= FALTAS_PIERDE_DERECHO)
            {
                return new DecisionReservaCursosClub
                {
                    Nivel = nivel.Nivel,
                    Titular = nivel.Titular,
                    Faltas = faltas.Value,
                    DerechoPerdido = true,
                    Motivo = $"Ha faltado {faltas.Value} veces a cursos reservados con el club Platino: ha perdido la reserva sin señal y esta " +
                        "inscripción se paga como las demás."
                };
            }
            return new DecisionReservaCursosClub
            {
                Aplica = true,
                Nivel = nivel.Nivel,
                Titular = nivel.Titular,
                Faltas = faltas.Value,
                Motivo = Texto(faltas.Value)
            };
        }

        /// <summary>El aviso para quien inscribe (de usted).</summary>
        public static string Texto(int faltas)
        {
            string base_ = "Reserva del club Platino: no se adelanta la señal; el curso le sale gratis y sin cupón.";
            int quedan = FALTAS_PIERDE_DERECHO - faltas;
            return faltas <= 0
                ? base_ + $" Si falta {FALTAS_PIERDE_DERECHO} veces, pierde este derecho."
                : base_ + $" Lleva {faltas} {(faltas == 1 ? "falta" : "faltas")}: " +
                  (quedan == 1 ? "a la próxima pierde este derecho." : $"a las {quedan} próximas pierde este derecho.");
        }

        /// <summary>La referencia del beneficio en dbo.ClubBeneficios: la inscripción (idempotente por ella).</summary>
        public static string Referencia(int inscripcion) => "Inscripcion " + inscripcion;

        public static ApunteBeneficioClub Apunte(DecisionReservaCursosClub decision, string empresa, string cliente, int inscripcion,
            string tituloEvento, DateTime fechaEvento, string usuario, DateTime ahora)
        {
            return new ApunteBeneficioClub
            {
                Empresa = empresa,
                Cliente = cliente,
                Titular = decision?.Titular ?? cliente,
                Nivel = ReglaNivelClubTienda.Texto(decision?.Nivel ?? NivelClub.Platino),
                Clave = ClavesBeneficioClub.RESERVA_CURSOS,
                Fecha = ahora,
                Importe = null,
                Detalle = $"Reserva sin señal de «{tituloEvento?.Trim()}» del {fechaEvento:dd/MM/yy}",
                Origen = OrigenesBeneficioClub.AUTOMATICO,
                Referencia = Referencia(inscripcion),
                Usuario = usuario
            };
        }
    }

    /// <summary>Cuenta las faltas con la reserva del club (sustituible en los tests).</summary>
    public interface ILectorFaltasReservaCursosClub
    {
        /// <summary>Inscripciones con el beneficio ReservaCursos (no anulado) de ese titular o ficha que acabaron en «No asistió».</summary>
        int Faltas(string empresa, string titular, string cliente);
    }

    public class LectorFaltasReservaCursosClubSql : ILectorFaltasReservaCursosClub
    {
        internal const int TIMEOUT_SEGUNDOS = 10;

        /// <summary>Una lectura, solo para Platino con el interruptor encendido. La referencia es «Inscripcion {Id}».</summary>
        internal const string SQL_FALTAS = @"SELECT COUNT(*)
FROM dbo.ClubBeneficios b WITH (NOLOCK)
INNER JOIN EventosInscripciones i WITH (NOLOCK) ON b.Referencia = 'Inscripcion ' + CAST(i.Id AS varchar(10))
WHERE b.Empresa = @empresa AND b.Clave = @clave AND b.Anulado = 0 AND (b.Titular = @titular OR b.Cliente = @cliente)
  AND i.Estado = @noAsistio";

        private readonly string cadenaConexion;

        public LectorFaltasReservaCursosClubSql(string cadenaConexion)
        {
            this.cadenaConexion = cadenaConexion;
        }

        public static LectorFaltasReservaCursosClubSql DesdeConfiguracion()
        {
            ConnectionStringSettings origen = ConfigurationManager.ConnectionStrings["NestoConnection"];
            if (origen == null || string.IsNullOrWhiteSpace(origen.ConnectionString))
            {
                return null;
            }
            return new LectorFaltasReservaCursosClubSql(new SqlConnectionStringBuilder(origen.ConnectionString)
            {
                ApplicationName = RepositorioClubSql.NOMBRE_APLICACION
            }.ConnectionString);
        }

        public int Faltas(string empresa, string titular, string cliente)
        {
            using (var conexion = new SqlConnection(cadenaConexion))
            using (var comando = new SqlCommand(SQL_FALTAS, conexion) { CommandTimeout = TIMEOUT_SEGUNDOS })
            {
                comando.Parameters.AddWithValue("@empresa", empresa ?? string.Empty);
                comando.Parameters.AddWithValue("@clave", ClavesBeneficioClub.RESERVA_CURSOS);
                comando.Parameters.AddWithValue("@titular", (titular ?? cliente ?? string.Empty).Trim());
                comando.Parameters.AddWithValue("@cliente", (cliente ?? string.Empty).Trim());
                comando.Parameters.AddWithValue("@noAsistio", EstadoInscripcionEvento.NoAsistio.ToString());
                conexion.Open();
                return Convert.ToInt32(comando.ExecuteScalar());
            }
        }
    }

    /// <summary>
    /// El enganche en «Inscribir» (ServicioInscripcionesEventos). Nunca lanza: si algo falla, se reserva como siempre (con señal) y el fallo va
    /// a ELMAH. Solo pregunta al club si el interruptor está encendido, y las faltas solo si es Platino con beneficios.
    /// </summary>
    public static class ReservaCursosClub
    {
        internal static Func<IServicioClub> Servicio { get; set; } = () => new ServicioClub();
        internal static Func<string, bool> Encendida { get; set; } = LeerInterruptor;
        internal static Func<ILectorFaltasReservaCursosClub> Lector { get; set; } = () => LectorFaltasReservaCursosClubSql.DesdeConfiguracion();
        internal static Action<Exception> Registrador { get; set; } = ex => ElmahHelper.Log(ex, "Sistema (reserva de cursos del club)");

        internal static void Reiniciar()
        {
            Servicio = () => new ServicioClub();
            Encendida = LeerInterruptor;
            Lector = () => LectorFaltasReservaCursosClubSql.DesdeConfiguracion();
            Registrador = ex => ElmahHelper.Log(ex, "Sistema (reserva de cursos del club)");
        }

        private static bool LeerInterruptor(string empresa) => new ServicioClub().Parametros(empresa)?.ReservaCursos == true;

        public static DecisionReservaCursosClub Decidir(string empresa, string cliente)
        {
            try
            {
                if (!Encendida(empresa))
                {
                    return DecisionReservaCursosClub.No(ReglaReservaCursosClub.MOTIVO_APAGADA);
                }
                NivelVigenteClub nivel = Servicio().NivelVigente(empresa, cliente);
                int? faltas = null;
                if (nivel != null && nivel.ConBeneficios && nivel.Nivel == NivelClub.Platino)
                {
                    faltas = ContarFaltas(empresa, nivel.Titular, cliente);
                }
                return ReglaReservaCursosClub.Decidir(true, nivel, faltas);
            }
            catch (Exception ex)
            {
                Avisar(new Exception($"{ServicioClub.PREFIJO} [Reserva de cursos] No se ha podido decidir para el cliente {cliente}: {ex.Message}", ex));
                return DecisionReservaCursosClub.No("No se ha podido consultar el club: se reserva como siempre.");
            }
        }

        private static int? ContarFaltas(string empresa, string titular, string cliente)
        {
            try
            {
                using (new TransactionScope(TransactionScopeOption.Suppress))
                {
                    ILectorFaltasReservaCursosClub lector = Lector();
                    return lector?.Faltas(empresa, titular, cliente);
                }
            }
            catch (SqlException ex) when (ex.Number == RegistroBeneficiosClub.ERROR_OBJETO_NO_EXISTE)
            {
                // Sin dbo.ClubBeneficios no hay con qué contar las faltas: no se concede (RegistroBeneficiosClub ya avisa de la tabla).
                return null;
            }
            catch (Exception ex)
            {
                Avisar(new Exception($"{ServicioClub.PREFIJO} [Reserva de cursos] No se han podido contar las faltas del cliente {cliente}: {ex.Message}", ex));
                return null;
            }
        }

        /// <summary>Apunta el beneficio en el registro único (idempotente por la inscripción). Nunca lanza.</summary>
        public static void Apuntar(DecisionReservaCursosClub decision, string empresa, string cliente, int inscripcion, string tituloEvento,
            DateTime fechaEvento, string usuario, DateTime ahora)
        {
            if (decision == null || !decision.Aplica)
            {
                return;
            }
            RegistroBeneficiosClub.Apuntar(ReglaReservaCursosClub.Apunte(decision, empresa, cliente, inscripcion, tituloEvento, fechaEvento, usuario, ahora));
        }

        private static void Avisar(Exception ex)
        {
            try
            {
                Registrador?.Invoke(ex);
            }
            catch
            {
                // ni el aviso puede romper la inscripción
            }
        }
    }
}
