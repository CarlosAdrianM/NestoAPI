using Microsoft.VisualStudio.TestTools.UnitTesting;
using NestoAPI.Infraestructure.ValidadoresPedido;
using System.Collections.Generic;

namespace NestoAPI.Tests
{
    /// <summary>
    /// Lo que se prepara una vez para todas las pruebas del ensamblado.
    /// </summary>
    [TestClass]
    public static class InicializacionPruebas
    {
        /// <summary>
        /// Ofertas para profesionales (16/12/26): la validación de pedidos pregunta en cada producto qué ofertas son solo para profesionales.
        /// En las pruebas, ninguna (lo de hoy) y sin ir a la base de datos; las que lo necesitan ponen su propio lector.
        /// </summary>
        [AssemblyInitialize]
        public static void Inicializar(TestContext contexto)
        {
            OfertasSoloProfesionales.Lector = () => new HashSet<int>();
            OfertasSoloProfesionales.Invalidar();
            // Picking por tandas (30/12/26): apagado y sin base de datos; las pruebas que lo encienden ponen su propio lector.
            NestoAPI.Models.Picking.PickingTandas.LectorValor = clave => null;
            NestoAPI.Models.Picking.PickingTandas.HayTabla = () => false;
            // Fin de mes, «Al completar» con límite (novedad 1811): apagado y sin base de datos.
            NestoAPI.Infraestructure.Facturas.Agrupacion.InterruptorAlCompletarConLimite.LectorValor = () => null;
        }
    }
}
