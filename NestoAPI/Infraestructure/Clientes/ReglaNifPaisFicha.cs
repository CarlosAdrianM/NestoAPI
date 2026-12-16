using NestoAPI.Infraestructure.PedidosVenta.Retencion;
using System;
using System.Linq;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// Retención por NIF incorrecto, punto I (Carlos 16/12/26): el país va ligado a la ficha desde el alta. Un cliente de Portugal o de
    /// China no tiene NIF español, y eso no es un «NIF incorrecto»: con su país en la ficha sale EXTRANJERO solo
    /// (<see cref="ServicioValidacionNif.EstadoDe"/>). Para que no acabe como INCORRECTO (y con los pedidos retenidos), al dar de alta o
    /// al cambiar el NIF o el país, un NIF sin el formato de un NIF español (DNI, NIE o CIF; con «ES» delante también vale) con el país en
    /// España (o sin país) se rechaza con un 400 que pide elegir el país que expidió el documento. PURA.
    /// <para>No se exige: con el interruptor de la retención apagado (Clientes.RetenerNifIncorrecto), sin NIF (como hoy), con otro país,
    /// ni al modificar otros datos de una ficha antigua sin tocar el NIF ni el país.</para>
    /// </summary>
    public static class ReglaNifPaisFicha
    {
        public const string PAIS_ESPANA = "ES";

        /// <summary>El NIF sin espacios, guiones, puntos ni barras, en mayúsculas (lo que se compara y se mira).</summary>
        public static string Normalizar(string nif)
            => string.IsNullOrWhiteSpace(nif) ? null : new string(nif.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

        /// <summary>¿Es un NIF español bien formado (con o sin «ES» delante)?</summary>
        public static bool EsNifEspanol(string nif)
        {
            string limpio = Normalizar(nif);
            return limpio != null && ServicioValidacionNif.TieneFormatoNif(ServicioValidacionNif.NifParaCenso(limpio));
        }

        /// <summary>El motivo del 400 en el alta, o null si se puede guardar.</summary>
        public static string MotivoAlta(string nif, string pais, bool interruptorEncendido)
            => Motivo(nif, pais, interruptorEncendido);

        /// <summary>
        /// El motivo del 400 al modificar la ficha, o null. Solo si cambian el NIF o el país (<paramref name="paisNuevo"/> vacío = no
        /// cambia, como la ficha: solo se pisa si el DTO lo trae).
        /// </summary>
        public static string MotivoModificar(string nifAntes, string paisAntes, string nifNuevo, string paisNuevo, bool interruptorEncendido)
        {
            string paisDespues = string.IsNullOrWhiteSpace(paisNuevo) ? paisAntes : paisNuevo;
            bool cambiaNif = Normalizar(nifAntes) != Normalizar(nifNuevo);
            bool cambiaPais = !string.Equals(PaisOEspana(paisAntes), PaisOEspana(paisDespues), StringComparison.OrdinalIgnoreCase);
            return cambiaNif || cambiaPais ? Motivo(nifNuevo, paisDespues, interruptorEncendido) : null;
        }

        /// <summary>¿Ha cambiado lo que decide el estado del NIF (el NIF o el país)? Para liberar ya los pedidos retenidos.</summary>
        public static bool CambiaNifOPais(string nifAntes, string paisAntes, string nifNuevo, string paisNuevo)
            => Normalizar(nifAntes) != Normalizar(nifNuevo)
                || (!string.IsNullOrWhiteSpace(paisNuevo) && !string.Equals(PaisOEspana(paisAntes), PaisOEspana(paisNuevo), StringComparison.OrdinalIgnoreCase));

        private static string Motivo(string nif, string pais, bool interruptorEncendido)
        {
            if (!interruptorEncendido || Normalizar(nif) == null || PaisOEspana(pais) != PAIS_ESPANA || EsNifEspanol(nif))
            {
                return null;
            }
            return ReglaRetencionNif.MensajeNifSinFormatoEspanol(nif);
        }

        private static string PaisOEspana(string pais) => string.IsNullOrWhiteSpace(pais) ? PAIS_ESPANA : pais.Trim().ToUpperInvariant();
    }
}
