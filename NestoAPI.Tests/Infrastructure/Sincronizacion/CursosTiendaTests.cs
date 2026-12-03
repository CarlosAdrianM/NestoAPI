using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Controllers;
using NestoAPI.Infraestructure;
using NestoAPI.Infraestructure.Sincronizacion;
using NestoAPI.Models;
using NestoAPI.Models.Sincronizacion;
using System;
using System.Text.Json;

namespace NestoAPI.Tests.Infrastructure.Sincronizacion
{
    /// <summary>
    /// NestoAPI#700 corte 1 (Carlos 03/12/26, sugerencia 1586): los cursos simples (ficticios de grupo CUR) van a la tienda solo si están en
    /// la lista explícita Tienda.CursosPublicables, con los dos precios iguales al del curso, exentos y sin descuentos.
    /// </summary>
    [TestClass]
    public class CursosTiendaTests
    {
        [TestCleanup]
        public void Limpiar()
        {
            ListaCursosPublicablesTienda.Sustituto = null;
        }

        /// <summary>El 90079 tal como lo ve la puerta con la lista rellena (supuestos: estado 0, sin proveedores, familia normal).</summary>
        private static DatosPuertaPublicacion Curso90079()
        {
            return new DatosPuertaPublicacion
            {
                Numero = "90079",
                Grupo = "CUR",
                Subgrupo = "001",
                FamiliaCodigo = "NV",
                DescripcionFamilia = "Nueva Visión",
                DescripcionSubgrupo = "Cursos",
                Ficticio = true,
                Estado = 0,
                TieneProveedorPrincipalValido = true,
                Nombre = "CURSO DE PRUEBA",
                IvaRepercutido = "EX",
                EnListaCursosPublicables = true,
                PrecioCurso = 270M
            };
        }

        // ------------------------------------------------------------------ la lista

        [TestMethod]
        public void Interpretar_ComasPuntoYComaYEspacios_SinVacios()
        {
            var lista = ListaCursosPublicablesTienda.Interpretar(" 90079, 90080 ;;90081 ");

            Assert.AreEqual(3, lista.Count);
            Assert.IsTrue(lista.Contains("90080"));
            Assert.AreEqual(0, ListaCursosPublicablesTienda.Interpretar(null).Count, "sin fila, ninguno");
            Assert.AreEqual(0, ListaCursosPublicablesTienda.Interpretar("   ").Count, "vacía, ninguno");
        }

        [TestMethod]
        public void Contiene_ConLaListaDelParametro()
        {
            ListaCursosPublicablesTienda.Sustituto = () => "90079,90080";

            Assert.IsTrue(ListaCursosPublicablesTienda.Contiene("90079  "));
            Assert.IsFalse(ListaCursosPublicablesTienda.Contiene("90077"));
            Assert.IsFalse(ListaCursosPublicablesTienda.Contiene(null));
        }

        // ------------------------------------------------------------------ la puerta

        [TestMethod]
        public void Evaluar_CursoDeLaListaExentoYConPrecio_Publicable()
        {
            Assert.IsTrue(PuertaPublicacionTienda.Evaluar(Curso90079()).Publicable);
        }

        [TestMethod]
        public void Evaluar_CursoFueraDeLaLista_NoPublicable_ConMotivoLegible()
        {
            DatosPuertaPublicacion datos = Curso90079();
            datos.EnListaCursosPublicables = false;
            datos.PrecioCurso = null;

            ResultadoPuertaPublicacion r = PuertaPublicacionTienda.Evaluar(datos);

            Assert.IsFalse(r.Publicable);
            StringAssert.Contains(r.Motivo, "es un curso que no está en la lista de cursos publicables");
        }

        [TestMethod]
        public void Evaluar_OtroFicticio_SigueRechazadoComoSiempre()
        {
            DatosPuertaPublicacion datos = Curso90079();
            datos.Grupo = "COS";

            ResultadoPuertaPublicacion r = PuertaPublicacionTienda.Evaluar(datos);

            Assert.IsFalse(r.Publicable);
            Assert.AreEqual("es un producto ficticio", r.Motivo, "aunque su referencia estuviera en la lista: solo cursos");
        }

        [TestMethod]
        public void Evaluar_CursoDeLaListaNoExento_NoPublicable()
        {
            DatosPuertaPublicacion datos = Curso90079();
            datos.IvaRepercutido = "G21";

            ResultadoPuertaPublicacion r = PuertaPublicacionTienda.Evaluar(datos);

            Assert.IsFalse(r.Publicable);
            StringAssert.Contains(r.Motivo, "no exento");
        }

        [TestMethod]
        public void Evaluar_CursoDeLaListaSinPrecio_NoPublicable()
        {
            DatosPuertaPublicacion datos = Curso90079();
            datos.PrecioCurso = null;

            ResultadoPuertaPublicacion r = PuertaPublicacionTienda.Evaluar(datos);

            Assert.IsFalse(r.Publicable);
            Assert.AreEqual(PuertaPublicacionTienda.MOTIVO_CURSO_SIN_PRECIO, r.Motivo);
        }

        [TestMethod]
        public void Evaluar_CursoDeLaLista_SigueLasDemasReglas()
        {
            DatosPuertaPublicacion datos = Curso90079();
            datos.Nombre = " ";

            Assert.IsFalse(PuertaPublicacionTienda.Evaluar(datos).Publicable, "un curso sin nombre tampoco sale");
        }

        // ------------------------------------------------------------------ el precio

        [TestMethod]
        public void Precio_ElDeLaFichaDeTiendaConVistoBueno_SiNoElPvp_SiNoNada()
        {
            Assert.AreEqual(250M, ReglaPrecioCursoTienda.Precio(250M, true, 270M), "precio fijado en la ficha de tienda");
            Assert.AreEqual(270M, ReglaPrecioCursoTienda.Precio(Constantes.Productos.PVP_IVA_MISMO_QUE_PROFESIONAL, true, 270M),
                "el -1 de la ficha de los cursos no es un precio: el PVP");
            Assert.AreEqual(270M, ReglaPrecioCursoTienda.Precio(null, null, 270M));
            Assert.AreEqual(270M, ReglaPrecioCursoTienda.Precio(250M, false, 270M), "un precio fijo sin visto bueno no vale (#411)");
            Assert.IsNull(ReglaPrecioCursoTienda.Precio(0M, true, 0M), "ni la ficha ni Productos: no se publica");
            Assert.IsNull(ReglaPrecioCursoTienda.Precio(-1M, true, null));
        }

        [TestMethod]
        public void Aplicar_DosPreciosIgualesExentoYSinDescuentos()
        {
            // Lo que sale hoy del constructor para un curso con la ficha a -1: profesional = PVP y público = PVP × (1 + IVA)
            var dto = new ProductoDTO
            {
                PrecioProfesional = 270M,
                PrecioPublicoFinal = ProductoDTO.CalcularPrecioPublicoDesdePvp(270M, 21M, mismoQueProfesional: true),
                PorcentajeIva = 21M,
                DescuentoPorcentajeProfesional = 30M,
                DescuentoPorcentajePublico = 10M
            };
            Assert.AreEqual(326.70M, dto.PrecioPublicoFinal, "si ParametrosIVA no tuviera EX, hoy saldría con el 21 % encima");

            ReglaPrecioCursoTienda.Aplicar(dto, 270M);

            Assert.AreEqual(270M, dto.PrecioProfesional);
            Assert.AreEqual(270M, dto.PrecioPublicoFinal);
            Assert.AreEqual(0M, dto.PorcentajeIva);
            Assert.IsNull(dto.DescuentoPorcentajeProfesional);
            Assert.IsNull(dto.DescuentoPorcentajePublico);
        }

        // ------------------------------------------------------------------ el mensaje que viaja (para la sesión de la tienda)

        [TestMethod]
        public void Mensaje_Curso90079_ConLaListaRellena()
        {
            // El DTO como lo deja ProductoDTO.ConstruirParaPublicar para un ficticio (sin Stocks: no se calculan para ficticios),
            // con datos de ejemplo en lo que no se ha leído de la BD (nombre, familia, subgrupo, textos).
            var dto = new ProductoDTO
            {
                Producto = "90079",
                Nombre = "Curso de ejemplo",
                Familia = "Nueva Visión",
                FamiliaCodigo = "NV",
                PrecioProfesional = 270M,
                PrecioPublicoFinal = 270M,
                Estado = 0,
                Grupo = "CUR",
                SubgrupoCodigo = "001",
                Subgrupo = "Cursos",
                NombrePersonalizado = "Curso de ejemplo (nombre de la ficha de tienda)",
                Descripcion = "<p>Descripción de la ficha de tienda</p>",
                DescripcionBreve = "<p>Descripción breve</p>",
                TipoIva = "EX",
                PorcentajeIva = 0M
            };
            ReglaPrecioCursoTienda.Aplicar(dto, 270M);

            ProductoSyncMessage mensaje = GestorProductos.ConstruirMensaje(dto, "Nesto", "NUEVAVISION\\Laura");
            string json = JsonSerializer.Serialize((object)mensaje, new JsonSerializerOptions { WriteIndented = true });
            Console.WriteLine(json);

            StringAssert.Contains(json, "\"PrecioProfesional\": 270");
            StringAssert.Contains(json, "\"PrecioPublicoFinal\": 270");
            StringAssert.Contains(json, "\"TipoIva\": \"EX\"");
            StringAssert.Contains(json, "\"Grupo\": \"CUR\"");
            StringAssert.Contains(json, "\"Stocks\": []");
            StringAssert.Contains(json, "\"CantidadDisponibleTotal\": 0");
        }

        // ------------------------------------------------------------------ el aviso a quien guarda la ficha de tienda

        [TestMethod]
        public void AvisoNoPublicable_DiceElMotivo()
        {
            string aviso = PrestashopProductosController.AvisoNoPublicable("90081 ", PuertaPublicacionTienda.MOTIVO_CURSO_FUERA_DE_LA_LISTA);

            Assert.AreEqual("Guardado en Nesto, pero el producto 90081 no se publica en la tienda: " +
                "es un curso que no está en la lista de cursos publicables (Tienda.CursosPublicables).", aviso);
        }
    }
}
