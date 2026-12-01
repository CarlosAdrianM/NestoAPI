using NestoAPI.Infraestructure.Facturas;
using NestoAPI.Models;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.EnvioDocumentosCorreo
{
    /// <summary>Una persona de contacto del contacto del pedido, con lo que la regla necesita.</summary>
    public class PersonaCorreoFacturacion
    {
        public string Nombre { get; set; }
        public string Correo { get; set; }
        public short Cargo { get; set; }
        public short Estado { get; set; }
    }

    /// <summary>Lo que el envío del pedido valorado a facturación necesita leer del pedido y de la ficha.</summary>
    public class DatosValoradoFacturacion
    {
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        /// <summary><see cref="ReglaDocumentoNoDescargable.NoSeSirvePedido"/>: empresa espejo o pedido sin IVA de cabecera.</summary>
        public bool NoSeSirve { get; set; }
        public bool NotaEntrega { get; set; }
        /// <summary>La casilla «Albarán valorado» de la ficha del contacto del pedido (el cliente de entrega).</summary>
        public bool AlbaranValorado { get; set; }
        public List<PersonaCorreoFacturacion> Personas { get; set; } = new List<PersonaCorreoFacturacion>();
    }

    /// <summary>
    /// LA REGLA (pura) de la incidencia 1534 (Carlos 01/12/26). Un cliente con «Albarán valorado» desmarcado no quiere que sus
    /// empleados vean precios en ningún papel. Solo se le manda el pedido CON precios cuando lo mandamos nosotros por correo a la
    /// persona de contacto con cargo 22 (factura por correo) del contacto del pedido, y si la ficha dice «sin valorar», con la
    /// confirmación del usuario. Aquí SOLO cargo 22: no se cae a «la primera persona que haya» (como sí hace el correo de
    /// domiciliaciones).
    /// </summary>
    public static class ReglaValoradoAFacturacion
    {
        public static string MotivoSinCargoFacturacion(string contacto) =>
            $"El cliente no tiene ninguna persona de contacto con el cargo «factura por correo» (22) y un correo válido en el contacto {contacto?.Trim()}. " +
            "Añádala en la ficha del cliente para poder enviarle el pedido con precios.";

        public static string MotivoNotaEntrega(int pedido) => $"El pedido {pedido} es una nota de entrega: no lleva precios.";

        /// <summary>Los correos (válidos y sin repetir) de las personas activas con cargo 22, y sus nombres.</summary>
        public static (List<string> Correos, string Nombre) Destinatarios(IEnumerable<PersonaCorreoFacturacion> personas)
        {
            var correos = new List<string>();
            var nombres = new List<string>();
            foreach (PersonaCorreoFacturacion persona in (personas ?? Enumerable.Empty<PersonaCorreoFacturacion>())
                .Where(p => p != null
                    && p.Cargo == Constantes.Clientes.PersonasContacto.CARGO_FACTURA_POR_CORREO
                    && p.Estado >= Constantes.Clientes.PersonasContacto.ESTADO_POR_DEFECTO))
            {
                List<string> suyos = GestorEnvioDocumentosCorreo.CorreosValidosSinRepetir(new[] { persona.Correo })
                    .Where(c => !correos.Contains(c, System.StringComparer.OrdinalIgnoreCase))
                    .ToList();
                if (!suyos.Any())
                {
                    continue;
                }
                correos.AddRange(suyos);
                string nombre = persona.Nombre?.Trim();
                if (!string.IsNullOrEmpty(nombre) && !nombres.Contains(nombre))
                {
                    nombres.Add(nombre);
                }
            }
            return (correos, nombres.Any() ? string.Join(", ", nombres) : null);
        }

        /// <summary>Con la ficha «sin valorar» hace falta la confirmación del usuario; con «valorado», no.</summary>
        public static bool NecesitaConfirmacion(bool albaranValorado) => !albaranValorado;

        public static string Aviso(IEnumerable<string> correos) =>
            "La ficha de este cliente indica que sus documentos van sin valorar (sin precios). " +
            $"Se enviará con precios únicamente a {string.Join(", ", correos ?? Enumerable.Empty<string>())}. Confirme para continuar.";

        /// <summary>El resultado del ensayo (y lo que se comprueba antes de enviar). Sin pedido: null.</summary>
        public static ResultadoValoradoFacturacionDTO Evaluar(DatosValoradoFacturacion datos, int pedido)
        {
            if (datos == null)
            {
                return null;
            }
            var destinatarios = Destinatarios(datos.Personas);
            bool necesitaConfirmacion = NecesitaConfirmacion(datos.AlbaranValorado);
            string motivo = datos.NoSeSirve
                ? ReglaDocumentoNoDescargable.Mensaje(pedido.ToString(System.Globalization.CultureInfo.InvariantCulture))
                : datos.NotaEntrega
                    ? MotivoNotaEntrega(pedido)
                    : !destinatarios.Correos.Any()
                        ? MotivoSinCargoFacturacion(datos.Contacto)
                        : null;
            return new ResultadoValoradoFacturacionDTO
            {
                SePuede = motivo == null,
                Motivo = motivo,
                AlbaranValorado = datos.AlbaranValorado,
                NecesitaConfirmacion = necesitaConfirmacion,
                Destinatarios = destinatarios.Correos,
                NombreContacto = destinatarios.Nombre,
                Aviso = necesitaConfirmacion && destinatarios.Correos.Any() ? Aviso(destinatarios.Correos) : null
            };
        }
    }
}
