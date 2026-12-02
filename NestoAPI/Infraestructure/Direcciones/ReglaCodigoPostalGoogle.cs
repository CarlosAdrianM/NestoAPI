using System;

namespace NestoAPI.Infraestructure.Direcciones
{
    /// <summary>Incidencia 1540: qué se hace con el código postal que da Google.</summary>
    public enum DecisionCodigoPostalGoogle
    {
        /// <summary>No hay nada que contrastar (existe en la tabla, extranjero o sin CP): se queda el de Google.</summary>
        SinCambios,
        /// <summary>No existe; la segunda fuente da otro que SÍ tenemos (misma provincia): se usa ese.</summary>
        Corregido,
        /// <summary>No existe y la segunda fuente da el mismo: es un CP nuevo de verdad, se acepta el de Google.</summary>
        ConfirmadoNuevo,
        /// <summary>No existe y la segunda fuente no lo confirma ni da uno nuestro (o no contesta): se sigue con el de Google y queda rastro.</summary>
        SinContrastar
    }

    /// <summary>
    /// Incidencia 1540 (01/12/26, Carlos): Google dio el 28949 (no existe) para la avenida de Montecarmelo de Madrid,
    /// que es la 28049, y el alta creó el CP inventado con ruta 00 y vendedor NV. No vale avisar y que el usuario
    /// corrija («va a dar a lo primero que vea si tiene prisa»): si el de Google no está en nuestra tabla, se mira en
    /// la segunda fuente (CartoCiudad, con los códigos postales de Correos) y, si da uno que tenemos, se usa ese.
    /// LA REGLA (pura).
    /// </summary>
    public static class ReglaCodigoPostalGoogle
    {
        /// <summary>
        /// ¿Hay que preguntar a la segunda fuente? Solo si Google da un CP, la dirección es de España (país vacío o ES)
        /// y el CP no está en nuestra tabla.
        /// </summary>
        public static bool HayQueContrastar(string codigoPostalGoogle, string paisIso, bool existeEnTabla)
            => !string.IsNullOrWhiteSpace(codigoPostalGoogle) && !GestorClientes.EsPaisExtranjero(paisIso) && !existeEnTabla;

        /// <summary>
        /// Lo que se hace con un CP de Google que no está en la tabla, según lo que da la segunda fuente.
        /// Solo se corrige dentro de la MISMA provincia (dos primeras cifras): la búsqueda por texto puede dar una calle
        /// homónima de otra provincia, y eso se revisa a mano.
        /// </summary>
        public static DecisionCodigoPostalGoogle Decidir(string codigoPostalGoogle, string codigoPostalSegundaFuente, bool segundaFuenteExisteEnTabla)
        {
            string google = codigoPostalGoogle?.Trim();
            string segunda = codigoPostalSegundaFuente?.Trim();
            if (string.IsNullOrEmpty(google))
            {
                return DecisionCodigoPostalGoogle.SinCambios;
            }
            if (string.IsNullOrEmpty(segunda))
            {
                return DecisionCodigoPostalGoogle.SinContrastar;
            }
            if (string.Equals(google, segunda, StringComparison.OrdinalIgnoreCase))
            {
                return DecisionCodigoPostalGoogle.ConfirmadoNuevo;
            }
            if (!MismaProvincia(google, segunda))
            {
                return DecisionCodigoPostalGoogle.SinContrastar;
            }
            return segundaFuenteExisteEnTabla ? DecisionCodigoPostalGoogle.Corregido : DecisionCodigoPostalGoogle.SinContrastar;
        }

        /// <summary>Las dos primeras cifras de un CP español (el código de provincia); null si no las tiene.</summary>
        public static string CodigoProvincia(string codigoPostal)
        {
            string cp = codigoPostal?.Trim();
            return cp != null && cp.Length >= 2 && char.IsDigit(cp[0]) && char.IsDigit(cp[1]) ? cp.Substring(0, 2) : null;
        }

        internal static bool MismaProvincia(string a, string b)
        {
            string pa = CodigoProvincia(a);
            return pa != null && pa == CodigoProvincia(b);
        }
    }
}
