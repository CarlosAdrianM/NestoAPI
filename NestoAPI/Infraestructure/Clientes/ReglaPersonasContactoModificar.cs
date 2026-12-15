using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// Sugerencia 1687 (Carlos 15/12/26): las personas de contacto al MODIFICAR la ficha (GestorClientes.PrepararClienteModificar),
    /// porque Nesto va a llevar a más gente a esa ventana. Tres fallos: el número de la nueva salía del máximo como TEXTO («9» gana a
    /// «10»: con 10 personas o más repetía un número y el guardado fallaba), el borrado se saltaba la siguiente al quitar mientras recorría
    /// por índice, y se creaban filas en blanco (el alta no las crea). Pura.
    /// </summary>
    public static class ReglaPersonasContactoModificar
    {
        /// <summary>El primer número cuando no hay ninguna persona: el mismo que el alta (PrepararClienteCrear empieza en 1).</summary>
        public const int PRIMER_NUMERO = 1;

        /// <summary>El número de la persona nueva: el máximo NUMÉRICO + 1 de los que hay (los que no son número no cuentan).</summary>
        public static int SiguienteNumero(IEnumerable<string> numerosExistentes)
        {
            int maximo = 0;
            foreach (string numero in numerosExistentes ?? Enumerable.Empty<string>())
            {
                if (EsNumero(numero, out int n) && n > maximo)
                {
                    maximo = n;
                }
            }
            return maximo > 0 ? maximo + 1 : PRIMER_NUMERO;
        }

        /// <summary>Sin nombre ni correo: no se crea (como en el alta).</summary>
        public static bool EsFilaEnBlanco(PersonaContactoDTO persona)
            => persona == null || (string.IsNullOrWhiteSpace(persona.Nombre) && string.IsNullOrWhiteSpace(persona.CorreoElectronico));

        /// <summary>
        /// Las personas que el usuario ha quitado: las que la ventana enseña (todas las del contacto, BuscarPersonasContacto no filtra) y
        /// no vuelven en la petición. Las de un número que no es número no se borran nunca: la ventana las recibe como «1»
        /// (LeerPersonasContacto) y no pueden volver con el suyo.
        /// </summary>
        public static List<PersonaContactoCliente> ABorrar(IEnumerable<PersonaContactoCliente> existentes, IEnumerable<PersonaContactoDTO> peticion)
        {
            var enLaPeticion = new HashSet<int>((peticion ?? Enumerable.Empty<PersonaContactoDTO>()).Where(p => p != null && p.Numero > 0).Select(p => p.Numero));
            return (existentes ?? Enumerable.Empty<PersonaContactoCliente>())
                .Where(p => EsNumero(p.Número, out int n) && !enLaPeticion.Contains(n))
                .ToList();
        }

        private static bool EsNumero(string numero, out int n)
            => int.TryParse(numero?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out n);
    }
}
