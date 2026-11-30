using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.Clientes;
using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Tests.Infrastructure.Clientes
{
    /// <summary>
    /// Nesto#656 / NestoApp#303 (sugerencia 1516, Carlos 30/11/26): el nombre de cada estado del cliente (tabla EstadosCliente),
    /// una lectura por empresa y en caché unos minutos; si no se puede leer, null y nunca lanza.
    /// </summary>
    [TestClass]
    public class NombresEstadoClienteTests
    {
        private static NombresEstadoCliente.FilaEstadoCliente Fila(short numero, string descripcion)
            => new NombresEstadoCliente.FilaEstadoCliente { Numero = numero, Descripcion = descripcion };

        private static readonly List<NombresEstadoCliente.FilaEstadoCliente> FILAS_EMPRESA_1 = new List<NombresEstadoCliente.FilaEstadoCliente>
        {
            // char(50) con su relleno, como vienen de la BD
            Fila(0, "Visita de comercial                               "),
            Fila(-1, "Nulo                                              "),
            Fila(4, "Escuela                                           "),
            Fila(7, "                                                  ")
        };

        [TestCleanup]
        public void Limpiar() => NombresEstadoCliente.Reiniciar();

        [TestMethod]
        public void Componer_RecortaLasDescripcionesYDescartaLasVacias()
        {
            IReadOnlyDictionary<short, string> nombres = NombresEstadoCliente.Componer(FILAS_EMPRESA_1);

            Assert.AreEqual("Visita de comercial", nombres[0]);
            Assert.AreEqual("Nulo", nombres[-1]);
            Assert.AreEqual("Escuela", nombres[4]);
            Assert.IsFalse(nombres.ContainsKey(7), "Una descripción en blanco no es un nombre");
            Assert.AreEqual(0, NombresEstadoCliente.Componer(null).Count);
        }

        [TestMethod]
        public void Nombre_EstadoConocidoDesconocidoONulo()
        {
            NombresEstadoCliente.Configurar(_ => FILAS_EMPRESA_1);

            Assert.AreEqual("Escuela", NombresEstadoCliente.Nombre("1  ", 4));
            Assert.IsNull(NombresEstadoCliente.Nombre("1", 99), "Estado sin fila en la tabla");
            Assert.IsNull(NombresEstadoCliente.Nombre("1", 7), "Estado con la descripción en blanco");
            Assert.IsNull(NombresEstadoCliente.Nombre("1", null));
        }

        [TestMethod]
        public void SinLectorConfigurado_TodoNull()
        {
            NombresEstadoCliente.Reiniciar();

            Assert.IsNull(NombresEstadoCliente.Nombre("1", 0));
            Assert.IsNull(NombresEstadoCliente.DeLaEmpresa("1"));
        }

        [TestMethod]
        public void UnaLecturaPorEmpresaMientrasDuraLaCache_YOtraAlCaducar()
        {
            var lecturas = new List<string>();
            DateTime ahora = new DateTime(2026, 11, 30, 10, 0, 0);
            NombresEstadoCliente.Configurar(e => { lecturas.Add(e); return FILAS_EMPRESA_1; }, nuevoReloj: () => ahora);

            var lista = new List<ClienteDTO>
            {
                new ClienteDTO { empresa = "1", estado = 0 },
                new ClienteDTO { empresa = "1", estado = 4 },
                new ClienteDTO { empresa = "3", estado = 0 },
                new ClienteDTO { empresa = "1", estado = -1 }
            };
            NombresEstadoCliente.Rellenar(lista);
            NombresEstadoCliente.Rellenar(lista);

            CollectionAssert.AreEqual(new[] { "1", "3" }, lecturas, "Una lectura por empresa, aunque se busque dos veces");
            CollectionAssert.AreEqual(new[] { "Visita de comercial", "Escuela", "Visita de comercial", "Nulo" },
                lista.Select(c => c.nombreEstado).ToList());

            ahora = ahora + NombresEstadoCliente.DURACION_CACHE + TimeSpan.FromSeconds(1);
            NombresEstadoCliente.Rellenar(new List<ClienteDTO> { new ClienteDTO { empresa = "1", estado = 0 } });
            Assert.AreEqual(3, lecturas.Count, "Caducada la caché, se vuelve a leer");
        }

        [TestMethod]
        public void SiLaTablaNoSePuedeLeer_NullUnSoloRegistroYNoLanza()
        {
            var errores = new List<Exception>();
            int lecturas = 0;
            NombresEstadoCliente.Configurar(_ => { lecturas++; throw new InvalidOperationException("El nombre de objeto 'EstadosCliente' no es válido."); },
                errores.Add);

            var lista = new List<ClienteDTO> { new ClienteDTO { empresa = "1", estado = 0 }, new ClienteDTO { empresa = "1", estado = 4 } };
            NombresEstadoCliente.Rellenar(lista);
            NombresEstadoCliente.Rellenar(lista);

            Assert.IsTrue(lista.All(c => c.nombreEstado == null));
            Assert.AreEqual(1, lecturas, "El fallo también se guarda: no se insiste en cada búsqueda");
            Assert.AreEqual(1, errores.Count, "ELMAH una vez");
            StringAssert.Contains(errores[0].Message, "EstadosCliente");
        }

        [TestMethod]
        public void Rellenar_ConListaNulaOElementosNulos_NoLanza()
        {
            NombresEstadoCliente.Configurar(_ => FILAS_EMPRESA_1);

            NombresEstadoCliente.Rellenar((IEnumerable<ClienteDTO>)null);
            NombresEstadoCliente.Rellenar((ClienteDTO)null);
            var lista = new List<ClienteDTO> { null, new ClienteDTO { empresa = null, estado = 4 } };
            NombresEstadoCliente.Rellenar(lista);

            Assert.AreEqual("Escuela", lista[1].nombreEstado, "Sin empresa, la de por defecto");
        }

        [TestMethod]
        public void Sql_LeeSoloNumeroYDescripcionDeLaEmpresa()
        {
            StringAssert.Contains(NombresEstadoCliente.SQL_NOMBRES, "FROM EstadosCliente WHERE Empresa = @p0");
            StringAssert.Contains(NombresEstadoCliente.SQL_NOMBRES, "Número AS Numero");
            StringAssert.Contains(NombresEstadoCliente.SQL_NOMBRES, "Descripción AS Descripcion");
        }
    }
}
