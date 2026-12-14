using FakeItEasy;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ModeloSugerenciasProductos.Aceptacion;
using ModeloSugerenciasProductos.Evaluacion;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Agencias.RepartoPropio.ModeloTiemposParada;
using NestoAPI.Infraestructure.Modelos;
using NestoAPI.Infraestructure.Notificaciones;
using NestoAPI.Infraestructure.PedidosCompra.PlazosEntrega.ModeloPlazos;
using NestoAPI.Infraestructure.Remesas.ModeloImpagados;
using NestoAPI.Infraestructure.SugerenciasProductos;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Mail;
using System.Security.Principal;
using System.Web.Http;
using System.Web.Http.Results;

namespace NestoAPI.Tests.Infrastructure.Modelos
{
    /// <summary>
    /// Carlos, 14/12/26: el registro único de entrenamientos (dbo.ModelosEntrenamientos), la nota real por semana (dbo.ModelosNotaSemanal),
    /// el boletín de los lunes y GET api/Modelos/Resumen / POST api/Modelos/Boletin/Ensayo. Sin BD: todo con dobles.
    /// </summary>
    [TestClass]
    public class ModelosIATests
    {
        private static readonly DateTime Lunes = new DateTime(2026, 12, 14, 8, 35, 0);

        [TestInitialize]
        public void Inicializar() => RegistroEntrenamientosModelos.ReiniciarAvisos();

        // ---------------- Registro de entrenamientos ----------------

        [TestMethod]
        public void Registro_ConTabla_Inserta()
        {
            IAlmacenEntrenamientosModelos almacen = A.Fake<IAlmacenEntrenamientosModelos>();
            _ = A.CallTo(() => almacen.TablaExiste()).Returns(true);
            var errores = new List<Exception>();
            var fila = new FilaEntrenamientoModelo { Modelo = ClavesModelos.LLAMADAS, Resultado = ResultadosEntrenamiento.PROMOVIDO, ModeloActivo = true };

            Assert.IsTrue(new RegistroEntrenamientosModelos(() => almacen, errores.Add).Apuntar(fila));

            A.CallTo(() => almacen.Insertar(fila)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(0, errores.Count);
        }

        [TestMethod]
        public void Registro_SinTabla_AvisaUnaVezEnElmahYSigue()
        {
            IAlmacenEntrenamientosModelos almacen = A.Fake<IAlmacenEntrenamientosModelos>();
            _ = A.CallTo(() => almacen.TablaExiste()).Returns(false);
            var errores = new List<Exception>();
            var registro = new RegistroEntrenamientosModelos(() => almacen, errores.Add);

            Assert.IsFalse(registro.Apuntar(new FilaEntrenamientoModelo { Modelo = ClavesModelos.LLAMADAS }));
            Assert.IsFalse(registro.Apuntar(new FilaEntrenamientoModelo { Modelo = ClavesModelos.SUGERENCIAS }));

            A.CallTo(() => almacen.Insertar(A<FilaEntrenamientoModelo>._)).MustNotHaveHappened();
            Assert.AreEqual(1, errores.Count, "una sola vez");
            StringAssert.Contains(errores[0].Message, "Scripts/ModelosEntrenamientos.sql");
        }

        [TestMethod]
        public void Registro_FallaLaBdOElmah_NuncaLanza()
        {
            IAlmacenEntrenamientosModelos almacen = A.Fake<IAlmacenEntrenamientosModelos>();
            _ = A.CallTo(() => almacen.TablaExiste()).Returns(true);
            _ = A.CallTo(() => almacen.Insertar(A<FilaEntrenamientoModelo>._)).Throws(new InvalidOperationException("tiempo de espera"));
            var registro = new RegistroEntrenamientosModelos(() => almacen, _ => throw new Exception("ELMAH caído"));

            Assert.IsFalse(registro.Apuntar(new FilaEntrenamientoModelo { Modelo = ClavesModelos.ACEPTACION }));
            Assert.IsFalse(new RegistroEntrenamientosModelos(() => throw new Exception("sin cadena"), _ => { }).Apuntar(new FilaEntrenamientoModelo()));
        }

        [TestMethod]
        public void Registro_LaConsultaDeLasUltimasTraeLaUltimaYLaActiva()
        {
            StringAssert.Contains(AlmacenEntrenamientosModelosSql.SQL_ULTIMAS, "WITH (NOLOCK)");
            StringAssert.Contains(AlmacenEntrenamientosModelosSql.SQL_ULTIMAS, "t.Ultima = 1 OR (t.ModeloActivo = 1 AND t.UltimaSegunActivo = 1)");
            StringAssert.Contains(AlmacenEntrenamientosModelosSql.SQL_INSERTAR, "SET ModeloActivo = 0 WHERE Modelo = @modelo");
        }

        [TestMethod]
        public void FilaSugerencias_PasariaEsPromovidoConP3YReglasDeReferencia()
        {
            IEvaluacionModeloSugerencias e = A.Fake<IEvaluacionModeloSugerencias>();
            _ = A.CallTo(() => e.Modelo).Returns(new ResultadoRanking { P3 = 0.31, Ndcg3 = 0.4, Sesiones = 900 });
            _ = A.CallTo(() => e.Reglas).Returns(new ResultadoRanking { P3 = 0.28, Ndcg3 = 0.38 });
            _ = A.CallTo(() => e.SinEstado).Returns(new ResultadoRanking { P3 = 0.305 });

            FilaEntrenamientoModelo f = ReentrenamientoModeloSugerenciasJobsService.FilaRegistro(EstadoEntrenamientoSugerencias.Pasaria, "pasa", "job mensual",
                Lunes, Lunes.AddMinutes(40), e, null, "ruta");

            Assert.AreEqual(ClavesModelos.SUGERENCIAS, f.Modelo);
            Assert.AreEqual(ResultadosEntrenamiento.PROMOVIDO, f.Resultado);
            Assert.IsTrue(f.ModeloActivo);
            Assert.AreEqual("P@3", f.MetricaPrincipal);
            Assert.AreEqual(0.31, f.ValorCandidato.Value, 1e-9);
            Assert.AreEqual(0.28, f.ValorReferencia.Value, 1e-9);
            Assert.IsNull(f.ValorActivo, "sin examen no hay modelo en uso medido en la misma validación");
            Assert.AreEqual(2400, f.Segundos);
            StringAssert.Contains(f.Detalle, "SinEstadoP3");
            Assert.AreEqual(ResultadosEntrenamiento.NO_PROMOVIDO,
                ReentrenamientoModeloSugerenciasJobsService.FilaRegistro(EstadoEntrenamientoSugerencias.NoPasaria, "no", "x", Lunes, Lunes, e, null, null).Resultado);
            Assert.AreEqual(ResultadosEntrenamiento.SIN_EXAMEN,
                ReentrenamientoModeloSugerenciasJobsService.FilaRegistro(EstadoEntrenamientoSugerencias.SinExamen, "faltan", "x", Lunes, Lunes, e, null, null).Resultado);
            Assert.AreEqual(ResultadosEntrenamiento.ERROR,
                ReentrenamientoModeloSugerenciasJobsService.FilaRegistro(EstadoEntrenamientoSugerencias.Error, "falla", "x", Lunes, Lunes, null, null, null).Resultado);
        }

        [TestMethod]
        public void FilaAceptacion_AucFrenteAlOrdenDeHoyYBayesDeReferencia()
        {
            var meta = new MetadatosModeloAceptacion { Auc = 0.71, AucActual = 0.65, AucBayes = 0.68, PrecisionPrimera = 0.4, PrecisionPrimeraActual = 0.35,
                FilasEntrenamiento = 3000, FilasValidacion = 600, PositivosValidacion = 120 };

            FilaEntrenamientoModelo f = ReentrenamientoModeloAceptacionJobsService.FilaRegistro(EstadoEntrenamientoAceptacion.Pasa, "pasa", "job semanal",
                Lunes, Lunes.AddMinutes(2), meta);

            Assert.AreEqual(ClavesModelos.ACEPTACION, f.Modelo);
            Assert.AreEqual(ResultadosEntrenamiento.PROMOVIDO, f.Resultado);
            Assert.AreEqual(0.65, f.ValorActivo.Value, 1e-9);
            Assert.AreEqual(0.71, f.ValorCandidato.Value, 1e-9);
            Assert.AreEqual(0.68, f.ValorReferencia.Value, 1e-9);
            Assert.AreEqual(120, f.PositivosExamen);
            Assert.AreEqual(ResultadosEntrenamiento.DATOS_INSUFICIENTES,
                ReentrenamientoModeloAceptacionJobsService.FilaRegistro(EstadoEntrenamientoAceptacion.DatosInsuficientes, "pocas", "x", Lunes, Lunes, null).Resultado);
        }

        [TestMethod]
        public void EntrenamientosPropios_ActivoEsPromovidoYSinMetricaSinDatos()
        {
            var activo = new EntrenamientoModeloImpagos { Id = 5, Fecha = new DateTime(2026, 11, 1), ModeloActivo = true, AucModelo = 0.8, AucRegla = 0.7 };
            var ultimo = new EntrenamientoModeloImpagos { Id = 7, Fecha = new DateTime(2026, 12, 13), ModeloActivo = false, AucModelo = 0.79, Motivo = "no mejora" };

            List<FilaEntrenamientoModelo> filas = EntrenamientosPropios.DeImpagados(ultimo, activo);

            Assert.AreEqual(2, filas.Count);
            Assert.AreEqual(ResultadosEntrenamiento.NO_PROMOVIDO, filas[0].Resultado);
            Assert.AreEqual(ResultadosEntrenamiento.PROMOVIDO, filas[1].Resultado);
            Assert.AreEqual(1, EntrenamientosPropios.DeImpagados(activo, activo).Count, "la misma fila no se cuenta dos veces");
            Assert.AreEqual(ResultadosEntrenamiento.DATOS_INSUFICIENTES,
                EntrenamientosPropios.DePlazos(new EntrenamientoModeloPlazos { Id = 1, Fecha = Lunes }, null)[0].Resultado);
            Assert.AreEqual("parada lenta",
                EntrenamientosPropios.DeTiempos(new EntrenamientoModeloTiemposParada { Id = 1, Fecha = Lunes, Veredicto = "parada lenta" }, null)[0].Motivo);
        }

        // ---------------- Nota real por semana ----------------

        [TestMethod]
        public void SemanasCerradas_EsperanLaMadurezYSonLunes()
        {
            List<DateTime> semanas = ReglaNotaSemanal.SemanasCerradas(new DateTime(2026, 12, 14), 9, 3);

            // Hoy, lunes 14/12, con 9 días de madurez: la semana del 30/11 todavía no (acaba el 06/12 y madura el 16/12); la del 23/11, sí
            CollectionAssert.AreEqual(new[] { new DateTime(2026, 11, 9), new DateTime(2026, 11, 16), new DateTime(2026, 11, 23) }, semanas);
            Assert.IsTrue(semanas.All(s => s.DayOfWeek == DayOfWeek.Monday));
            Assert.AreEqual(new DateTime(2026, 12, 7), ReglaNotaSemanal.SemanasCerradas(new DateTime(2026, 12, 14), 0, 1)[0], "sin madurez, la semana pasada");
        }

        [TestMethod]
        public void NotaSemanal_CalculaSoloLasQueFaltanYSinCasosNoApunta()
        {
            FuenteNotaModelo fuente = CatalogoNotaModelos.De(ClavesModelos.IMPAGADOS);
            var obs = new List<ObservacionModelo>
            {
                new ObservacionModelo { Fecha = new DateTime(2026, 11, 2), Puntuacion = 0.9, Positivo = true },
                new ObservacionModelo { Fecha = new DateTime(2026, 11, 3), Puntuacion = 0.1, Positivo = false },
                new ObservacionModelo { Fecha = new DateTime(2026, 11, 4), Puntuacion = 0.2, Positivo = false },
                new ObservacionModelo { Fecha = new DateTime(2026, 11, 10), Puntuacion = 0.5, Positivo = false }
            };
            var semanas = new[] { new DateTime(2026, 10, 26), new DateTime(2026, 11, 2), new DateTime(2026, 11, 9) };

            List<FilaNotaSemanal> filas = ReglaNotaSemanal.Calcular(fuente, obs, semanas, new HashSet<DateTime> { new DateTime(2026, 11, 9) }, Lunes);

            Assert.AreEqual(1, filas.Count, "la del 26/10 no tiene casos y la del 09/11 ya estaba");
            Assert.AreEqual(new DateTime(2026, 11, 2), filas[0].Semana);
            Assert.AreEqual(MetricasNota.AUC, filas[0].Metrica);
            Assert.AreEqual(1.0, filas[0].Valor.Value, 1e-9);
            Assert.AreEqual(3, filas[0].Casos);
            Assert.AreEqual(1, filas[0].Positivos);

            List<FilaNotaSemanal> sinPositivos = ReglaNotaSemanal.Calcular(fuente, obs, new[] { new DateTime(2026, 11, 9) }, null, Lunes);
            Assert.IsNull(sinPositivos.Single().Valor, "un AUC sin positivos no se puede calcular, pero la semana queda apuntada");
        }

        [TestMethod]
        public void NotaSemanal_PrecisionEn20PorVendedorConVeinteContactosOMas()
        {
            var obs = new List<ObservacionModelo>();
            for (int i = 0; i < 25; i++)
            {
                // Los 10 primeros de MPP (más probables) piden: P@20 = 10/20
                obs.Add(new ObservacionModelo { Fecha = new DateTime(2026, 11, 2), Grupo = "MPP", Clave = "C" + i, Puntuacion = 1 - i / 100.0, Positivo = i < 10 });
            }
            for (int i = 0; i < 5; i++)
            {
                obs.Add(new ObservacionModelo { Fecha = new DateTime(2026, 11, 2), Grupo = "LHY", Clave = "L" + i, Puntuacion = 0.5, Positivo = true });
            }

            (double? valor, int casos, int? positivos) = ReglaNotaSemanal.PrecisionEnK(obs, 20);

            Assert.AreEqual(0.5, valor.Value, 1e-9);
            Assert.AreEqual(25, casos, "LHY no llega a 20 contactos: no cuenta");
            Assert.AreEqual(10, positivos);
        }

        [TestMethod]
        public void NotaSemanal_PlazosErrorMedioYTarde()
        {
            var obs = new List<ObservacionModelo>
            {
                new ObservacionModelo { Fecha = Lunes, Error = 3 },
                new ObservacionModelo { Fecha = Lunes, Error = -1 },
                new ObservacionModelo { Fecha = Lunes, Error = 0 }
            };
            Assert.AreEqual(4 / 3.0, ReglaNotaSemanal.Medir(MetricasNota.ERROR_MEDIO_DIAS, obs).valor.Value, 1e-9);
            Assert.AreEqual(1 / 3.0, ReglaNotaSemanal.Medir(MetricasNota.PCT_TARDE, obs).valor.Value, 1e-9);
        }

        [TestMethod]
        public void NotaSemanal_Servicio_SinTablaNoHaceNada_YUnModeloQueFallaNoParaALosDemas()
        {
            IAlmacenNotaSemanal sinTabla = A.Fake<IAlmacenNotaSemanal>();
            _ = A.CallTo(() => sinTabla.TablaExiste()).Returns(false);
            var errores = new List<Exception>();
            Assert.IsFalse(new ServicioNotaSemanalModelos(sinTabla, () => Lunes, errores.Add).Calcular().TablaExiste);
            A.CallTo(() => sinTabla.Leer(A<FuenteNotaModelo>._, A<DateTime>._, A<DateTime>._)).MustNotHaveHappened();
            Assert.AreEqual(1, errores.Count);

            IAlmacenNotaSemanal almacen = A.Fake<IAlmacenNotaSemanal>();
            _ = A.CallTo(() => almacen.TablaExiste()).Returns(true);
            _ = A.CallTo(() => almacen.SemanasCalculadas(A<DateTime>._)).Returns(new HashSet<(string, DateTime)>());
            _ = A.CallTo(() => almacen.Leer(A<FuenteNotaModelo>.That.Matches(f => f.Modelo == ClavesModelos.LLAMADAS), A<DateTime>._, A<DateTime>._))
                .Throws(new Exception("El nombre de columna 'PedidoEn7Dias' no es válido."));
            _ = A.CallTo(() => almacen.Leer(A<FuenteNotaModelo>.That.Matches(f => f.Modelo == ClavesModelos.ACEPTACION), A<DateTime>._, A<DateTime>._))
                .ReturnsLazily((FuenteNotaModelo f, DateTime d, DateTime h) => new List<ObservacionModelo>
                {
                    new ObservacionModelo { Fecha = d, Puntuacion = 0.8, Positivo = true },
                    new ObservacionModelo { Fecha = d, Puntuacion = 0.2, Positivo = false }
                });
            errores.Clear();

            ResultadoNotaSemanal r = new ServicioNotaSemanalModelos(almacen, () => Lunes, errores.Add).Calcular();

            Assert.IsTrue(r.Errores.ContainsKey(ClavesModelos.LLAMADAS));
            Assert.AreEqual(1, r.Insertadas[ClavesModelos.ACEPTACION]);
            A.CallTo(() => almacen.Insertar(A<IReadOnlyList<FilaNotaSemanal>>.That.Matches(l => l.All(f => f.Modelo == ClavesModelos.ACEPTACION))))
                .MustHaveHappenedOnceExactly();
            Assert.AreEqual(1, errores.Count);
        }

        [TestMethod]
        public void NotaSemanal_Idempotente_ConTodoCalculadoNoLee()
        {
            IAlmacenNotaSemanal almacen = A.Fake<IAlmacenNotaSemanal>();
            _ = A.CallTo(() => almacen.TablaExiste()).Returns(true);
            var hechas = new HashSet<(string, DateTime)>();
            foreach (FuenteNotaModelo f in CatalogoNotaModelos.Fuentes)
            {
                foreach (DateTime s in ReglaNotaSemanal.SemanasCerradas(Lunes.Date, f.DiasMadurez))
                {
                    _ = hechas.Add((f.Modelo, s));
                }
            }
            _ = A.CallTo(() => almacen.SemanasCalculadas(A<DateTime>._)).Returns(hechas);

            _ = new ServicioNotaSemanalModelos(almacen, () => Lunes, _ => { }).Calcular();

            A.CallTo(() => almacen.Leer(A<FuenteNotaModelo>._, A<DateTime>._, A<DateTime>._)).MustNotHaveHappened();
            A.CallTo(() => almacen.Insertar(A<IReadOnlyList<FilaNotaSemanal>>._)).MustNotHaveHappened();
        }

        [TestMethod]
        public void Catalogo_LasConsultasSonDeSoloLecturaConNolock()
        {
            foreach (FuenteNotaModelo f in CatalogoNotaModelos.Fuentes)
            {
                StringAssert.Contains(f.Sql, "WITH (NOLOCK)", f.Modelo);
                Assert.IsFalse(f.Sql.ToUpperInvariant().Contains("UPDATE") || f.Sql.ToUpperInvariant().Contains("INSERT") || f.Sql.ToUpperInvariant().Contains("DELETE"), f.Modelo);
            }
            Assert.AreEqual(ClavesModelos.Todos.Length, CatalogoNotaModelos.Fuentes.Count + CatalogoNotaModelos.SinNota.Count, "cada modelo, con nota o con su porqué");
        }

        // ---------------- Boletín ----------------

        private static List<FilaEntrenamientoModelo> Entrenamientos() => new List<FilaEntrenamientoModelo>
        {
            new FilaEntrenamientoModelo { Id = 1, Modelo = ClavesModelos.LLAMADAS, Fecha = new DateTime(2026, 12, 12, 2, 30, 0), Resultado = ResultadosEntrenamiento.PROMOVIDO,
                ModeloActivo = true, Motivo = "se promueve porque GANA: el candidato sube el AUC (AUC +0,004) y la P@20 no baja más de lo tolerado (P@20 +0,3 puntos)" },
            new FilaEntrenamientoModelo { Id = 2, Modelo = ClavesModelos.LLAMADAS_SUBGRUPO, Fecha = new DateTime(2026, 12, 12, 3, 30, 0), Resultado = ResultadosEntrenamiento.SIN_EXAMEN,
                Motivo = "todavía no hay examen suficiente: 900 contactos (40 positivos) desde el 04/12/2026, que el modelo activo no vio; hacen falta 28 días (14 para aprender y 14 para examinar): faltan 21 días" },
            new FilaEntrenamientoModelo { Id = 3, Modelo = ClavesModelos.SUGERENCIAS, Fecha = new DateTime(2026, 11, 14, 2, 30, 0), Resultado = ResultadosEntrenamiento.NO_PROMOVIDO, Motivo = "no mejora a reglas-1" },
            new FilaEntrenamientoModelo { Id = 4, Modelo = ClavesModelos.SUGERENCIAS, Fecha = new DateTime(2026, 10, 10, 2, 30, 0), Resultado = ResultadosEntrenamiento.PROMOVIDO, ModeloActivo = true },
            new FilaEntrenamientoModelo { Id = 5, Modelo = ClavesModelos.ACEPTACION, Fecha = new DateTime(2026, 12, 13, 3, 30, 0), Resultado = ResultadosEntrenamiento.DATOS_INSUFICIENTES, Motivo = "pocas respuestas" },
            new FilaEntrenamientoModelo { Id = 6, Modelo = ClavesModelos.IMPAGADOS, Fecha = new DateTime(2026, 12, 13, 4, 0, 0), Resultado = ResultadosEntrenamiento.NO_PROMOVIDO, Motivo = "no mejora" },
            new FilaEntrenamientoModelo { Id = 7, Modelo = ClavesModelos.PLAZOS, Fecha = new DateTime(2026, 12, 14, 4, 10, 0), Resultado = ResultadosEntrenamiento.NO_PROMOVIDO, Motivo = "igual" },
            new FilaEntrenamientoModelo { Id = 8, Modelo = ClavesModelos.TIEMPOS_PARADA, Fecha = new DateTime(2026, 12, 13, 1, 0, 0), Resultado = ResultadosEntrenamiento.NO_PROMOVIDO, Motivo = "igual" }
        };

        private static List<FilaNotaSemanal> Notas()
        {
            var notas = new List<FilaNotaSemanal>();
            double[] auc = { 0.70, 0.71, 0.715, 0.72, 0.73 };
            for (int i = 0; i < auc.Length; i++)
            {
                notas.Add(new FilaNotaSemanal { Modelo = ClavesModelos.LLAMADAS, Semana = new DateTime(2026, 10, 19).AddDays(7 * i), Metrica = MetricasNota.AUC, Valor = auc[i], Casos = 1000 });
            }
            notas.Add(new FilaNotaSemanal { Modelo = ClavesModelos.LLAMADAS, Semana = new DateTime(2026, 11, 16), Metrica = MetricasNota.P20, Valor = 0.4, Casos = 1000 });
            notas.Add(new FilaNotaSemanal { Modelo = ClavesModelos.PLAZOS, Semana = new DateTime(2026, 11, 30), Metrica = MetricasNota.ERROR_MEDIO_DIAS, Valor = 3.0, Casos = 20 });
            notas.Add(new FilaNotaSemanal { Modelo = ClavesModelos.PLAZOS, Semana = new DateTime(2026, 12, 7), Metrica = MetricasNota.ERROR_MEDIO_DIAS, Valor = 4.0, Casos = 20 });
            return notas;
        }

        [TestMethod]
        public void Boletin_LineaDeArribaYUnaLineaPorModelo()
        {
            BoletinModelosDTO b = ReglaBoletinModelos.Construir(Lunes, Entrenamientos(), Notas(),
                new Dictionary<string, DateTime?> { [ClavesModelos.LLAMADAS_SUBGRUPO] = new DateTime(2026, 11, 7) });

            Assert.AreEqual("Esta semana: 1 promovido, 4 se quedan como estaban, 2 sin datos suficientes", b.Resumen);
            Assert.AreEqual(7, b.Modelos.Count);
            StringAssert.StartsWith(b.Texto, "Esta semana: 1 promovido");

            ResumenModeloDTO llamadas = b.Modelos[0];
            Assert.AreEqual(ReglaBoletinModelos.PROMOVIDO, llamadas.Categoria);
            Assert.AreEqual(new DateTime(2026, 12, 12, 2, 30, 0), llamadas.EnUsoDesde);
            Assert.AreEqual(4, llamadas.Nota.Count, "las últimas 4 semanas");
            Assert.AreEqual("nota real (AUC, 4 semanas): 0,710 · 0,715 · 0,720 · 0,730 (mejora)", llamadas.Tendencia);
            StringAssert.Contains(llamadas.Linea, "Llamadas sugeridas: esta semana, el 12/12/2026: promovido. Se promueve porque GANA");

            ResumenModeloDTO subgrupo = b.Modelos[1];
            Assert.AreEqual(ReglaBoletinModelos.SIN_DATOS, subgrupo.Categoria);
            StringAssert.Contains(subgrupo.FaltaExamen, "faltan 21 días");
            Assert.AreEqual(new DateTime(2026, 11, 7), subgrupo.EnUsoDesde, "sin fila activa en el registro, la fecha del fichero");
            StringAssert.Contains(subgrupo.Tendencia, "no se guarda qué subgrupo eligió el vendedor");

            ResumenModeloDTO sugerencias = b.Modelos[2];
            Assert.AreEqual(ReglaBoletinModelos.SE_QUEDA, sugerencias.Categoria, "no entrenó esta semana: sigue el que estaba");
            Assert.AreEqual(new DateTime(2026, 10, 10, 2, 30, 0), sugerencias.EnUsoDesde);
            StringAssert.Contains(sugerencias.Linea, "sin entrenar esta semana; el último, el 14/11/2026");

            ResumenModeloDTO plazos = b.Modelos[5];
            Assert.AreEqual("nota real (error medio, 2 semanas): 3,0 días · 4,0 días (empeora)", plazos.Tendencia, "en el error, subir es empeorar");
            StringAssert.Contains(b.Modelos[6].Tendencia, "minutos previstos");
        }

        [TestMethod]
        public void Boletin_SinNadaApuntado_SieteSinDatos()
        {
            BoletinModelosDTO b = ReglaBoletinModelos.Construir(Lunes, null, null);

            Assert.AreEqual("Esta semana: 0 promovidos, 0 se quedan como estaban, 7 sin datos suficientes", b.Resumen);
            StringAssert.Contains(b.Modelos[0].Linea, "sin entrenamientos apuntados");
            StringAssert.Contains(b.Modelos[0].Linea, "Sin modelo en uso");
        }

        [TestMethod]
        public void Boletin_ConError_LoCuentaAparte()
        {
            var filas = new List<FilaEntrenamientoModelo>
            {
                new FilaEntrenamientoModelo { Modelo = ClavesModelos.LLAMADAS, Fecha = Lunes.AddDays(-2), Resultado = ResultadosEntrenamiento.ERROR, Motivo = "sin memoria" }
            };
            StringAssert.EndsWith(ReglaBoletinModelos.Construir(Lunes, filas, null).Resumen, ", 1 con error");
        }

        [TestMethod]
        public void UnaFrase_CortaLosMotivosLargos()
        {
            string largo = new string('a', 400);
            Assert.AreEqual(ReglaBoletinModelos.LARGO_MOTIVO, ReglaBoletinModelos.UnaFrase(largo).Length);
            Assert.AreEqual("hola", ReglaBoletinModelos.UnaFrase(" hola. "));
            Assert.IsNull(ReglaBoletinModelos.UnaFrase(" "));
        }

        private sealed class Envio
        {
            public IRegistroBoletinModelos Registro = A.Fake<IRegistroBoletinModelos>();
            public IServicioNotificacionesPush Notificaciones = A.Fake<IServicioNotificacionesPush>();
            public IServicioCorreoElectronico Correo = A.Fake<IServicioCorreoElectronico>();
            public List<MailMessage> Correos = new List<MailMessage>();
            public string Parametro = "direccion@nuevavision.es; mal; carlosadrian@nuevavision.es";

            public Envio()
            {
                _ = A.CallTo(() => Correo.EnviarCorreoSMTP(A<MailMessage>._)).Invokes((MailMessage m) => Correos.Add(m)).Returns(true);
            }

            public ServicioBoletinModelos Servicio() => new ServicioBoletinModelos(
                new List<Func<List<FilaEntrenamientoModelo>>> { Entrenamientos, () => throw new Exception("tabla de tiempos caída") },
                _ => Notas(), () => new Dictionary<string, DateTime?>(), Registro, Notificaciones, Correo, () => Parametro, _ => null, () => Lunes, _ => { });
        }

        [TestMethod]
        public void Boletin_SeEnviaUnaVezPorSemana()
        {
            var e = new Envio();

            ResultadoEnvioBoletinDTO r = e.Servicio().EnviarSemanal();

            Assert.IsFalse(r.YaEnviado);
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Carlos" }, r.Avisados, "los mismos que los avisos de los modelos");
            CollectionAssert.AreEqual(new[] { "direccion@nuevavision.es", "carlosadrian@nuevavision.es" }, r.Correos, "la dirección mal escrita se salta");
            A.CallTo(() => e.Notificaciones.GuardarEnBuzonDeUsuario("NUEVAVISION\\Carlos", Constantes.Aplicaciones.NESTO,
                A<NotificacionPushDTO>.That.Matches(n => n.Titulo == ServicioBoletinModelos.TITULO && n.Cuerpo.StartsWith("Esta semana: ")
                    && n.Tipo == NotificacionesController.TIPO_AVISO_NESTO))).MustHaveHappenedOnceExactly();
            StringAssert.StartsWith(e.Correos[0].Subject, "Boletín de los modelos: Esta semana:");
            Assert.IsTrue(e.Correos[0].IsBodyHtml);
            A.CallTo(() => e.Registro.Apuntar(new DateTime(2026, 12, 14), A<string>._, BoletinModelosJobsService.USUARIO)).MustHaveHappenedOnceExactly();

            _ = A.CallTo(() => e.Registro.EnviadoEl(A<DateTime>._)).Returns(Lunes);
            ResultadoEnvioBoletinDTO otra = e.Servicio().EnviarSemanal();
            Assert.IsTrue(otra.YaEnviado);
            A.CallTo(() => e.Notificaciones.GuardarEnBuzonDeUsuario(A<string>._, A<string>._, A<NotificacionPushDTO>._)).MustHaveHappenedOnceExactly();
            Assert.AreEqual(2, e.Correos.Count, "la segunda vez no sale nada");
        }

        [TestMethod]
        public void Boletin_SinCorreosConfigurados_SoloCampana()
        {
            var e = new Envio { Parametro = null };
            ResultadoEnvioBoletinDTO r = e.Servicio().EnviarSemanal();
            Assert.AreEqual(1, r.Avisados.Count);
            Assert.AreEqual(0, r.Correos.Count);
        }

        [TestMethod]
        public void Boletin_Ensayo_SoloAQuienLoPideYNoCuentaComoEnviado()
        {
            var e = new Envio();

            ResultadoEnvioBoletinDTO r = e.Servicio().Ensayo("NUEVAVISION\\Laura", "laura@nuevavision.es");

            Assert.IsTrue(r.Ensayo);
            CollectionAssert.AreEqual(new[] { "NUEVAVISION\\Laura" }, r.Avisados);
            CollectionAssert.AreEqual(new[] { "laura@nuevavision.es" }, r.Correos);
            A.CallTo(() => e.Registro.Apuntar(A<DateTime>._, A<string>._, A<string>._)).MustNotHaveHappened();
            Assert.IsNull(ServicioBoletinModelos.DireccionEnsayo("cliente@gmail.com"));
        }

        // ---------------- Endpoints ----------------

        private static ModelosController Controlador(IServicioBoletinModelos servicio, params string[] roles)
            => new ModelosController(() => servicio)
            {
                Request = new HttpRequestMessage(),
                Configuration = new HttpConfiguration(),
                User = new GenericPrincipal(new GenericIdentity(@"NUEVAVISION\Prueba", "Bearer"), roles)
            };

        [TestMethod]
        public void Resumen_DireccionEInformaticaSi_ElRestoNo()
        {
            IServicioBoletinModelos servicio = A.Fake<IServicioBoletinModelos>();
            var boletin = new BoletinModelosDTO { Resumen = "Esta semana: …" };
            _ = A.CallTo(() => servicio.Resumen()).Returns(boletin);

            Assert.AreSame(boletin, ((OkNegotiatedContentResult<BoletinModelosDTO>)Controlador(servicio, "NUEVAVISION\\Dirección").GetResumen()).Content);
            Assert.AreSame(boletin, ((OkNegotiatedContentResult<BoletinModelosDTO>)Controlador(servicio, "Informática").GetResumen()).Content);

            var prohibido = (NegotiatedContentResult<string>)Controlador(servicio, "Almacén").GetResumen();
            Assert.AreEqual(HttpStatusCode.Forbidden, prohibido.StatusCode);
            Assert.AreEqual(ModelosController.MENSAJE_SIN_PERMISO, prohibido.Content);
            A.CallTo(() => servicio.Resumen()).MustHaveHappenedTwiceExactly();
        }

        [TestMethod]
        public void Ensayo_SoloDireccionEInformatica_YCorreoDeLaCasa()
        {
            IServicioBoletinModelos servicio = A.Fake<IServicioBoletinModelos>();

            Assert.AreEqual(HttpStatusCode.Forbidden, ((NegotiatedContentResult<string>)Controlador(servicio, "Vendedores").PostBoletinEnsayo()).StatusCode);
            Assert.IsInstanceOfType(Controlador(servicio, "Informática").PostBoletinEnsayo("alguien@gmail.com"), typeof(BadRequestErrorMessageResult));
            A.CallTo(() => servicio.Ensayo(A<string>._, A<string>._)).MustNotHaveHappened();

            _ = Controlador(servicio, "Informática").PostBoletinEnsayo("carlosadrian@nuevavision.es");
            A.CallTo(() => servicio.Ensayo(@"NUEVAVISION\Prueba", "carlosadrian@nuevavision.es")).MustHaveHappenedOnceExactly();
        }
    }
}
