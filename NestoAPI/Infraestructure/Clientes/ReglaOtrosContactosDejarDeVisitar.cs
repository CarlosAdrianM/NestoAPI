using NestoAPI.Models;
using NestoAPI.Models.Clientes;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Clientes
{
    /// <summary>
    /// Lo que hace falta saber de cada contacto de un cliente para decidir si el vendedor que se quita del rapport también lo lleva.
    /// </summary>
    public class FichaContactoDejarDeVisitar
    {
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public string Direccion { get; set; }
        public string Poblacion { get; set; }
        public short? Estado { get; set; }
        /// <summary>El vendedor de la ficha (estética).</summary>
        public string Vendedor { get; set; }
        /// <summary>El vendedor del grupo de peluquería (VendedoresClienteGrupoProducto, grupo PEL); null si no tiene.</summary>
        public string VendedorPeluqueria { get; set; }
    }

    /// <summary>Un contacto del mismo cliente que también lleva el vendedor que se quita (GET api/Clientes/DejarDeVisitar/OtrosContactos).</summary>
    public class OtroContactoDejarDeVisitarDTO
    {
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        /// <summary>«Dirección, Población» (la que haya).</summary>
        public string Direccion { get; set; }
        /// <summary>
        /// Sugerencia 752 (Carlos 14/12/26), aditivo: true si el contacto está en estado 7 (comisiona sin visita) y, al confirmarlo, SOLO
        /// se le cambia el vendedor (el mismo que se le pone al del rapport), sin tocar su estado ni lo demás. False: el mismo tratamiento
        /// que el del rapport.
        /// </summary>
        public bool SoloVendedor { get; set; }
        /// <summary>Lo que se le hará al confirmarlo, de usted, para enseñarlo tal cual.</summary>
        public string QueSeHara { get; set; }
    }

    /// <summary>
    /// Sugerencia 752 (Alberto Sancho) y caso del 39617 (11/12/26; Carlos 14/12/26). «Quitar de mi listado» en el rapport solo quita
    /// el CONTACTO del rapport; si el vendedor lleva más contactos de la misma ficha, se le PREGUNTA (nunca se quitan solos) y, si dice
    /// que sí, se les aplica EXACTAMENTE el mismo tratamiento (PUT api/Clientes/DejarDeVisitar con <see cref="ClienteCrear.OtrosContactos"/>).
    /// <para>«Suyo» es lo mismo que decide Nesto (y NestoApp) para el contacto del rapport: el vendedor de la ficha (estética) o el del grupo de
    /// peluquería es el que se quita. En la petición eso llega como VendedorEstetica/VendedorPeluqueria = «NV» (el que se lo quita), así
    /// que el vendedor se deduce del contacto del rapport.</para>
    /// <para>No se ofrecen los contactos anulados (estado negativo). Los de estado 7 (comisiona sin visita) SÍ (Carlos 14/12/26, el 0 del
    /// 39617 estaba en 7): no están en ningún listado de visitas y pasarlos por DejarDeVisitar los volvería visitables (estado 9), así que a
    /// esos SOLO se les cambia el vendedor, el mismo que se le pone al del rapport, como ya hace DejarDeVisitar con los 7 del vendedor
    /// telefónico (<see cref="AplicarSoloVendedor"/>); su estado no se toca.</para>
    /// Pura.
    /// </summary>
    public static class ReglaOtrosContactosDejarDeVisitar
    {
        public static bool MismoVendedor(string a, string b)
        {
            return !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
                && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private static bool EsVendedorQueSePuedeQuitar(string vendedor)
        {
            return !string.IsNullOrWhiteSpace(vendedor) && !MismoVendedor(vendedor, Constantes.Vendedores.VENDEDOR_GENERAL);
        }

        public static bool LlevaEstetica(FichaContactoDejarDeVisitar ficha, string vendedor) => ficha != null && EsVendedorQueSePuedeQuitar(vendedor) && MismoVendedor(ficha.Vendedor, vendedor);

        public static bool LlevaPeluqueria(FichaContactoDejarDeVisitar ficha, string vendedor) => ficha != null && EsVendedorQueSePuedeQuitar(vendedor) && MismoVendedor(ficha.VendedorPeluqueria, vendedor);

        public static bool EsSuyo(FichaContactoDejarDeVisitar ficha, string vendedor) => LlevaEstetica(ficha, vendedor) || LlevaPeluqueria(ficha, vendedor);

        /// <summary>Se puede ofrecer: no anulado (estado 0 o más). Los de estado 7 también, solo con el cambio de vendedor.</summary>
        private static bool EsOfrecible(FichaContactoDejarDeVisitar ficha)
        {
            return ficha?.Estado != null
                && ficha.Estado >= Constantes.Clientes.Estados.VISITA_PRESENCIAL;
        }

        /// <summary>Estado 7 (comisiona sin visita): solo se le cambia el vendedor.</summary>
        public static bool EsSoloVendedor(FichaContactoDejarDeVisitar ficha)
        {
            return ficha?.Estado == Constantes.Clientes.Estados.COMISIONA_SIN_VISITA;
        }

        public const string TEXTO_MISMO_TRATAMIENTO = "Se quita de su listado, como el contacto del rapport.";
        public const string TEXTO_SOLO_VENDEDOR = "Está en estado 7 (comisiona sin visita): solo se le cambia el vendedor, como al del rapport; su estado no se toca.";

        public static FichaContactoDejarDeVisitar Buscar(IEnumerable<FichaContactoDejarDeVisitar> fichas, string contacto)
        {
            return (fichas ?? Enumerable.Empty<FichaContactoDejarDeVisitar>())
                .FirstOrDefault(f => f != null && string.Equals(f.Contacto?.Trim(), contacto?.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// El vendedor que se quita según la petición del PUT: VendedorEstetica = «NV» → el de la ficha del rapport; si no,
        /// VendedorPeluqueria = «NV» → el de peluquería del rapport. Null si la petición no quita a nadie.
        /// </summary>
        public static string VendedorQueSeLoQuita(FichaContactoDejarDeVisitar fichaRapport, ClienteCrear peticion)
        {
            if (fichaRapport == null || peticion == null)
            {
                return null;
            }
            if (MismoVendedor(peticion.VendedorEstetica, Constantes.Vendedores.VENDEDOR_GENERAL) && EsVendedorQueSePuedeQuitar(fichaRapport.Vendedor))
            {
                return fichaRapport.Vendedor.Trim();
            }
            if (MismoVendedor(peticion.VendedorPeluqueria, Constantes.Vendedores.VENDEDOR_GENERAL) && EsVendedorQueSePuedeQuitar(fichaRapport.VendedorPeluqueria))
            {
                return fichaRapport.VendedorPeluqueria.Trim();
            }
            return null;
        }

        /// <summary>
        /// Los OTROS contactos del cliente que lleva <paramref name="vendedor"/>, solo si también lleva el del rapport (si no, el PUT no
        /// quitaría nada y no hay nada que preguntar). Sin anulados; los de estado 7, sí (solo el vendedor). En el orden de contacto.
        /// </summary>
        public static List<FichaContactoDejarDeVisitar> OtrosDelVendedor(IEnumerable<FichaContactoDejarDeVisitar> fichas, string contactoRapport, string vendedor)
        {
            List<FichaContactoDejarDeVisitar> todas = (fichas ?? Enumerable.Empty<FichaContactoDejarDeVisitar>()).Where(f => f != null).ToList();
            if (!EsSuyo(Buscar(todas, contactoRapport), vendedor))
            {
                return new List<FichaContactoDejarDeVisitar>();
            }
            return todas
                .Where(f => !string.Equals(f.Contacto?.Trim(), contactoRapport?.Trim(), StringComparison.OrdinalIgnoreCase))
                .Where(EsOfrecible)
                .Where(f => EsSuyo(f, vendedor))
                .OrderBy(f => f.Contacto?.Trim(), StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>Los contactos pedidos, sin blancos ni repetidos (y sin el del rapport, que ya va).</summary>
        public static List<string> Normalizar(IEnumerable<string> pedidos, string contactoRapport)
        {
            return (pedidos ?? Enumerable.Empty<string>())
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .Where(c => !string.Equals(c, contactoRapport?.Trim(), StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>
        /// Por qué no se pueden quitar los contactos pedidos (400, de usted); null si todos son del mismo cliente, los lleva el mismo
        /// vendedor que el del rapport y se pueden quitar.
        /// </summary>
        public static string MotivoNoSePuede(IEnumerable<FichaContactoDejarDeVisitar> fichas, ClienteCrear peticion, IEnumerable<string> pedidos)
        {
            List<string> contactos = Normalizar(pedidos, peticion?.Contacto);
            if (!contactos.Any())
            {
                return null;
            }
            string cliente = peticion?.Cliente?.Trim();
            string vendedor = VendedorQueSeLoQuita(Buscar(fichas, peticion?.Contacto), peticion);
            if (vendedor == null)
            {
                return $"No se pueden quitar otros contactos del cliente {cliente}: con esta petición no se quita a ningún vendedor del contacto {peticion?.Contacto?.Trim()}.";
            }
            List<FichaContactoDejarDeVisitar> suyos = OtrosDelVendedor(fichas, peticion.Contacto, vendedor);
            List<string> noSuyos = contactos.Where(c => Buscar(suyos, c) == null).ToList();
            if (!noSuyos.Any())
            {
                return null;
            }
            string lista = string.Join(", ", noSuyos);
            return noSuyos.Count == 1
                ? $"El contacto {lista} del cliente {cliente} no se puede quitar a la vez: no existe, está anulado o no lo lleva el vendedor {vendedor}. No se ha quitado nada."
                : $"Los contactos {lista} del cliente {cliente} no se pueden quitar a la vez: no existen, están anulados o no los lleva el vendedor {vendedor}. No se ha quitado nada.";
        }

        /// <summary>
        /// La petición para otro contacto: la misma que la del rapport (usuario, motivo y comentario), con «NV» en estética o peluquería
        /// solo donde ESE contacto lo lleva el vendedor (lo mismo que calcularía Nesto si el rapport fuese de ese contacto). Null si ya no
        /// lo lleva (lo ha movido el tratamiento de otro contacto): no hay nada que quitar.
        /// </summary>
        public static ClienteCrear PeticionParaContacto(ClienteCrear peticion, FichaContactoDejarDeVisitar fichaActual, string vendedor)
        {
            if (peticion == null || fichaActual == null)
            {
                return null;
            }
            bool estetica = LlevaEstetica(fichaActual, vendedor);
            bool peluqueria = LlevaPeluqueria(fichaActual, vendedor);
            if (!estetica && !peluqueria)
            {
                return null;
            }
            return new ClienteCrear
            {
                Empresa = peticion.Empresa,
                Cliente = peticion.Cliente,
                Contacto = fichaActual.Contacto,
                Usuario = peticion.Usuario,
                MotivoCambioEstado = peticion.MotivoCambioEstado,
                ComentarioCambioEstado = peticion.ComentarioCambioEstado,
                VendedorEstetica = estetica ? Constantes.Vendedores.VENDEDOR_GENERAL : null,
                VendedorPeluqueria = peluqueria ? Constantes.Vendedores.VENDEDOR_GENERAL : null
            };
        }

        public static string DireccionCorta(FichaContactoDejarDeVisitar ficha)
        {
            var partes = new[] { ficha?.Direccion?.Trim(), ficha?.Poblacion?.Trim() }.Where(p => !string.IsNullOrWhiteSpace(p));
            return string.Join(", ", partes);
        }

        public static OtroContactoDejarDeVisitarDTO ADto(FichaContactoDejarDeVisitar ficha)
        {
            return new OtroContactoDejarDeVisitarDTO
            {
                Contacto = ficha.Contacto?.Trim(),
                Nombre = ficha.Nombre?.Trim(),
                Direccion = DireccionCorta(ficha),
                SoloVendedor = EsSoloVendedor(ficha),
                QueSeHara = EsSoloVendedor(ficha) ? TEXTO_SOLO_VENDEDOR : TEXTO_MISMO_TRATAMIENTO
            };
        }

        /// <summary>El vendedor de peluquería (grupo PEL) de una entidad; null si no tiene la fila.</summary>
        public static VendedorClienteGrupoProducto FilaPeluqueria(Cliente cliente)
        {
            return cliente?.VendedoresClienteGrupoProductoes?
                .FirstOrDefault(v => string.Equals(v.GrupoProducto?.Trim(), Constantes.Productos.GRUPO_PELUQUERIA, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Sugerencia 752 (Carlos 14/12/26): a un contacto en estado 7 que lleva <paramref name="vendedor"/>, SOLO el cambio de vendedor: donde
        /// lo lleva en la ficha (estética), el vendedor que le ha quedado al del rapport tras su tratamiento; donde lo lleva en peluquería (y
        /// tiene la fila), el de peluquería que le ha quedado al del rapport. Ni su estado, ni el de su fila de peluquería, ni nada más; el
        /// usuario, sí (como en DejarDeVisitar). No crea filas de peluquería. True si ha cambiado algo.
        /// </summary>
        public static bool AplicarSoloVendedor(Cliente contacto, Cliente rapportTratado, string vendedor, string usuario)
        {
            if (contacto == null || rapportTratado == null)
            {
                return false;
            }
            FichaContactoDejarDeVisitar ficha = FichaDe(contacto);
            bool cambiado = false;
            string nuevoEstetica = rapportTratado.Vendedor?.Trim();
            if (LlevaEstetica(ficha, vendedor) && !string.IsNullOrWhiteSpace(nuevoEstetica) && !MismoVendedor(contacto.Vendedor, nuevoEstetica))
            {
                contacto.Vendedor = nuevoEstetica;
                cambiado = true;
            }
            VendedorClienteGrupoProducto filaContacto = FilaPeluqueria(contacto);
            string nuevoPeluqueria = FilaPeluqueria(rapportTratado)?.Vendedor?.Trim();
            if (filaContacto != null && LlevaPeluqueria(ficha, vendedor) && !string.IsNullOrWhiteSpace(nuevoPeluqueria)
                && !MismoVendedor(filaContacto.Vendedor, nuevoPeluqueria))
            {
                filaContacto.Vendedor = nuevoPeluqueria;
                filaContacto.Usuario = usuario;
                cambiado = true;
            }
            if (cambiado)
            {
                contacto.Usuario = usuario;
            }
            return cambiado;
        }

        /// <summary>La ficha de una entidad (la que ya ha tocado el tratamiento de otro contacto en la misma petición).</summary>
        public static FichaContactoDejarDeVisitar FichaDe(Cliente cliente)
        {
            if (cliente == null)
            {
                return null;
            }
            return new FichaContactoDejarDeVisitar
            {
                Contacto = cliente.Contacto,
                Nombre = cliente.Nombre,
                Direccion = cliente.Dirección,
                Poblacion = cliente.Población,
                Estado = cliente.Estado,
                Vendedor = cliente.Vendedor,
                VendedorPeluqueria = cliente.VendedoresClienteGrupoProductoes?
                    .FirstOrDefault(v => string.Equals(v.GrupoProducto?.Trim(), Constantes.Productos.GRUPO_PELUQUERIA, StringComparison.OrdinalIgnoreCase))?.Vendedor
            };
        }
    }
}
