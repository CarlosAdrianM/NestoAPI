using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Club;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Club
{
    /// <summary>
    /// NestoAPI#918 (Carlos 10/12/26): la Platino reserva un curso de pago sin adelantar la señal (gratis y sin cupón) y pierde el derecho a
    /// la tercera falta. Las tres llaves que la tienen apagada, que solo pregunta lo necesario y el apunte en el registro de beneficios.
    /// El enganche en «Inscribir» se prueba en EventosHorarioModalidadAsistenciaTests. Datos inventados.
    /// </summary>
    [TestClass]
    public class ReservaCursosClubTests
    {
        private IServicioClub servicio;
        private ILectorFaltasReservaCursosClub lector;

        private static NivelVigenteClub Nivel(NivelClub nivel, bool suspendido = false) =>
            new NivelVigenteClub { Nivel = nivel, Suspendido = suspendido, Sabido = true, Titular = "77001" };

        [TestInitialize]
        public void Inicializar()
        {
            ServicioClub.Invalidar();
            ReservaCursosClub.Reiniciar();
            RegistroBeneficiosClub.Reiniciar();
            servicio = A.Fake<IServicioClub>();
            lector = A.Fake<ILectorFaltasReservaCursosClub>();
            ReservaCursosClub.Servicio = () => servicio;
            ReservaCursosClub.Lector = () => lector;
            ReservaCursosClub.Encendida = e => true;
            ReservaCursosClub.Registrador = ex => { };
            RegistroBeneficiosClub.Registrador = ex => { };
        }

        [TestCleanup]
        public void Limpiar()
        {
            ServicioClub.Invalidar();
            ReservaCursosClub.Reiniciar();
            RegistroBeneficiosClub.Reiniciar();
        }

        // ---------------- La regla ----------------

        [TestMethod]
        public void Regla_Apagada_NoAplicaAunqueSeaPlatino()
        {
            DecisionReservaCursosClub d = ReglaReservaCursosClub.Decidir(false, Nivel(NivelClub.Platino), 0);

            Assert.IsFalse(d.Aplica);
            Assert.AreEqual(ReglaReservaCursosClub.MOTIVO_APAGADA, d.Motivo);
        }

        [TestMethod]
        public void Regla_Oro_NoAplica_SoloPlatino()
        {
            DecisionReservaCursosClub d = ReglaReservaCursosClub.Decidir(true, Nivel(NivelClub.Oro), 0);

            Assert.IsFalse(d.Aplica);
            Assert.IsFalse(d.DerechoPerdido);
            Assert.AreEqual(ReglaReservaCursosClub.MOTIVO_NO_PLATINO, d.Motivo);
        }

        [TestMethod]
        public void Regla_PlatinoSuspendida_NoAplica()
        {
            Assert.IsFalse(ReglaReservaCursosClub.Decidir(true, Nivel(NivelClub.Platino, suspendido: true), 0).Aplica);
            Assert.IsFalse(ReglaReservaCursosClub.Decidir(true, NivelVigenteClub.Sin("No es miembro."), 0).Aplica);
            Assert.IsFalse(ReglaReservaCursosClub.Decidir(true, null, 0).Aplica);
        }

        [TestMethod]
        public void Regla_PlatinoSinFaltas_Aplica_ConElTitularYElAviso()
        {
            DecisionReservaCursosClub d = ReglaReservaCursosClub.Decidir(true, Nivel(NivelClub.Platino), 0);

            Assert.IsTrue(d.Aplica);
            Assert.AreEqual("77001", d.Titular);
            Assert.AreEqual("Reserva del club Platino: no se adelanta la señal; el curso le sale gratis y sin cupón. Si falta 3 veces, pierde este derecho.", d.Motivo);
        }

        [TestMethod]
        public void Regla_DosFaltas_TodaviaAplica_YLaTerceraLeQuitaElDerecho()
        {
            DecisionReservaCursosClub dos = ReglaReservaCursosClub.Decidir(true, Nivel(NivelClub.Platino), 2);
            DecisionReservaCursosClub tres = ReglaReservaCursosClub.Decidir(true, Nivel(NivelClub.Platino), 3);

            Assert.IsTrue(dos.Aplica);
            StringAssert.Contains(dos.Motivo, "Lleva 2 faltas: a la próxima pierde este derecho.");
            Assert.IsFalse(tres.Aplica);
            Assert.IsTrue(tres.DerechoPerdido);
            StringAssert.Contains(tres.Motivo, "Ha faltado 3 veces");
        }

        [TestMethod]
        public void Regla_SinPoderContarLasFaltas_NoAplica()
        {
            DecisionReservaCursosClub d = ReglaReservaCursosClub.Decidir(true, Nivel(NivelClub.Platino), null);

            Assert.IsFalse(d.Aplica);
            Assert.IsFalse(d.DerechoPerdido);
            Assert.AreEqual(ReglaReservaCursosClub.MOTIVO_SIN_FALTAS, d.Motivo);
        }

        // ---------------- El enganche: solo pregunta lo necesario y nunca lanza ----------------

        [TestMethod]
        public void Decidir_Apagada_NiPreguntaAlClubNiCuentaFaltas()
        {
            ReservaCursosClub.Encendida = e => false;

            DecisionReservaCursosClub d = ReservaCursosClub.Decidir("1", "77001");

            Assert.IsFalse(d.Aplica);
            A.CallTo(() => servicio.NivelVigente(A<string>._, A<string>._)).MustNotHaveHappened();
            A.CallTo(() => lector.Faltas(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Decidir_Oro_NoCuentaFaltas()
        {
            A.CallTo(() => servicio.NivelVigente("1", "77002")).Returns(Nivel(NivelClub.Oro));

            Assert.IsFalse(ReservaCursosClub.Decidir("1", "77002").Aplica);
            A.CallTo(() => lector.Faltas(A<string>._, A<string>._, A<string>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Decidir_Platino_CuentaLasFaltasDelTitular()
        {
            A.CallTo(() => servicio.NivelVigente("1", "77002")).Returns(Nivel(NivelClub.Platino));
            A.CallTo(() => lector.Faltas("1", "77001", "77002")).Returns(1);

            DecisionReservaCursosClub d = ReservaCursosClub.Decidir("1", "77002");

            Assert.IsTrue(d.Aplica);
            Assert.AreEqual(1, d.Faltas);
        }

        [TestMethod]
        public void Decidir_FallanLasFaltas_NoAplica_YNoLanza()
        {
            var errores = new List<Exception>();
            ReservaCursosClub.Registrador = errores.Add;
            A.CallTo(() => servicio.NivelVigente("1", "77001")).Returns(Nivel(NivelClub.Platino));
            A.CallTo(() => lector.Faltas(A<string>._, A<string>._, A<string>._)).Throws(new InvalidOperationException("sin conexión"));

            Assert.IsFalse(ReservaCursosClub.Decidir("1", "77001").Aplica);
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public void Decidir_FallaElClub_NoAplica_YNoLanza()
        {
            A.CallTo(() => servicio.NivelVigente(A<string>._, A<string>._)).Throws(new InvalidOperationException("roto"));

            Assert.IsFalse(ReservaCursosClub.Decidir("1", "77001").Aplica);
        }

        // ---------------- El interruptor y el registro ----------------

        [TestMethod]
        public void Parametros_ReservaCursos_SoloConUno_YEnLasClaves()
        {
            Assert.IsFalse(ParametrosClub.Desde(new Dictionary<string, string>()).ReservaCursos);
            Assert.IsFalse(ParametrosClub.Desde(new Dictionary<string, string> { [ParametrosClub.CLAVE_RESERVA_CURSOS] = "si" }).ReservaCursos);
            Assert.IsTrue(ParametrosClub.Desde(new Dictionary<string, string> { [ParametrosClub.CLAVE_RESERVA_CURSOS] = "1" }).ReservaCursos);
            Assert.AreEqual("Club.ReservaCursos", ParametrosClub.CLAVE_RESERVA_CURSOS);
            CollectionAssert.Contains(ParametrosClub.Claves.ToList(), ParametrosClub.CLAVE_RESERVA_CURSOS);
        }

        [TestMethod]
        public void Apuntar_GuardaElBeneficioConLaInscripcionDeReferencia_YSinImporte()
        {
            IRepositorioBeneficiosClub repo = A.Fake<IRepositorioBeneficiosClub>();
            BeneficioClubRegistrado guardado = null;
            A.CallTo(() => repo.Insertar(A<BeneficioClubRegistrado>._)).ReturnsLazily((BeneficioClubRegistrado b) =>
            {
                guardado = b;
                return (7, false);
            });
            RegistroBeneficiosClub.Repositorio = () => repo;
            DecisionReservaCursosClub d = ReglaReservaCursosClub.Decidir(true, Nivel(NivelClub.Platino), 0);

            ReservaCursosClub.Apuntar(d, "1", "77002", 55, "Masterclass ", new DateTime(2027, 2, 3), "NUEVAVISION\\Reina", new DateTime(2027, 1, 20));

            Assert.AreEqual(ClavesBeneficioClub.RESERVA_CURSOS, guardado.Clave);
            Assert.AreEqual("Inscripcion 55", guardado.Referencia);
            Assert.AreEqual("Inscripcion 55", guardado.ReferenciaUnica);
            Assert.AreEqual("77001", guardado.Titular);
            Assert.AreEqual("77002", guardado.Cliente);
            Assert.AreEqual("Platino", guardado.Nivel);
            Assert.IsNull(guardado.Importe);
            Assert.AreEqual("Reserva sin señal de «Masterclass» del 03/02/27", guardado.Detalle);
            Assert.AreEqual("Reina", guardado.Usuario);
        }

        [TestMethod]
        public void Apuntar_SiNoAplica_NoApuntaNada()
        {
            IRepositorioBeneficiosClub repo = A.Fake<IRepositorioBeneficiosClub>();
            RegistroBeneficiosClub.Repositorio = () => repo;

            ReservaCursosClub.Apuntar(ReglaReservaCursosClub.Decidir(true, Nivel(NivelClub.Platino), 3), "1", "77002", 55, "X", DateTime.Today, "u", DateTime.Now);

            A.CallTo(() => repo.Insertar(A<BeneficioClubRegistrado>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void SqlFaltas_CuentaLasNoAsistidasDeLasInscripcionesConElBeneficio()
        {
            string sql = LectorFaltasReservaCursosClubSql.SQL_FALTAS;

            StringAssert.Contains(sql, "b.Referencia = 'Inscripcion ' + CAST(i.Id AS varchar(10))");
            StringAssert.Contains(sql, "b.Anulado = 0");
            StringAssert.Contains(sql, "(b.Titular = @titular OR b.Cliente = @cliente)");
            StringAssert.Contains(sql, "i.Estado = @noAsistio");
            Assert.AreEqual("Inscripcion 55", ReglaReservaCursosClub.Referencia(55));
        }
    }
}
