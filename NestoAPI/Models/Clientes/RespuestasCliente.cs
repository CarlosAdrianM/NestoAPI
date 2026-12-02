using System;
using System.Collections.Generic;
using System.Linq;
using System.Web;

namespace NestoAPI.Models.Clientes
{
    public class RespuestaNifNombreCliente
    {
        public bool NifValidado { get; set; }
        public string NifFormateado { get; set; }
        public string NombreFormateado { get; set; }
        // NestoAPI#327: literal devuelto por VNifV2 (IDENTIFICADO, NO IDENTIFICADO,
        // IDENTIFICADO-BAJA...), para persistirlo en ValidacionesNif.
        public string ResultadoAeat { get; set; }
        /// <summary>
        /// NestoAPI#388 (guarda 20/08/26): true = el NIF se ha dado por BUENO sin consultar a
        /// la AEAT porque no hay certificado vigente (caducado, pendiente de renovar). Los
        /// flujos siguen funcionando (alta de clientes, corregir NIF, facturar) pero NADA se
        /// cachea como validado: al importar el certificado renovado en el almacén todo vuelve
        /// a validarse de verdad, sin recompilar ni redesplegar.
        /// </summary>
        public bool SinVerificar { get; set; }
        /// <summary>
        /// NestoAPI#388 (guarda 21/08/26): true = el nombre lo iba a poner el censo de la AEAT
        /// (persona jurídica: el cliente manda el relleno "UNDEFINED" con el campo bloqueado) y
        /// NO se ha podido consultar. El cliente debe DESBLOQUEAR el campo del nombre y exigir
        /// que lo escriba el usuario: aquí se devuelve vacío, nunca el relleno.
        /// </summary>
        public bool NombreLoDebeEscribirElUsuario { get; set; }
        public bool ExisteElCliente { get; set; }
        public string NumeroCliente { get; set; }
        public short EstadoCliente { get; set; }
        public string Empresa { get; set; }
        public string Contacto { get; set; }
    }

    public class RespuestaDatosGeneralesClientes
    {
        public string CodigoPostal { get; set; }
        public string DireccionFormateada { get; set; }
        public string Poblacion { get; set; }
        public string Provincia { get; set; }
        public string Ruta { get; set; }
        public string TelefonoFormateado { get; set; }
        public string VendedorEstetica { get; set; }
        public string VendedorPeluqueria { get; set; }
        public List<ClienteTelefonoLookup> ClientesMismoTelefono { get; set; }
        /// <summary>
        /// NestoAPI#874: el número propio es válido pero Google no lo encuentra en esa calle y CP. DireccionFormateada ya lo lleva;
        /// el cliente pregunta con <see cref="AvisoNumero"/> y, si el usuario acepta, manda ClienteCrear.NumeroConfirmadoSinGoogle.
        /// </summary>
        public bool NumeroSinConfirmarPorGoogle { get; set; }
        /// <summary>NestoAPI#874: la pregunta (de usted) cuando <see cref="NumeroSinConfirmarPorGoogle"/>; null si no.</summary>
        public string AvisoNumero { get; set; }
        /// <summary>
        /// Incidencia 1540: el CP que se mandó (el de Google) cuando no existía y se ha corregido con CartoCiudad;
        /// <see cref="CodigoPostal"/> ya trae el bueno. Null si no se ha corregido.
        /// </summary>
        public string CodigoPostalGoogle { get; set; }
    }

    public class ClienteTelefonoLookup
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
    }

    public class RespuestaDatosBancoCliente
    {
        public bool DatosPagoValidos { get; set; }
        public bool IbanValido { get; set; }
        public string Iban { get; set; }
        public string IbanFormateado { get; set; }
    }
}