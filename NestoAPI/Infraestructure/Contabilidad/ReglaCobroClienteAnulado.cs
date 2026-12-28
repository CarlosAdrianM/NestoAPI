using NestoAPI.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Contabilidad
{
    /// <summary>Lo que hace falta de una ficha (cliente y contacto) para saber si está anulada.</summary>
    public class FichaClienteEstado
    {
        public string Empresa { get; set; }
        public string Cliente { get; set; }
        public string Contacto { get; set; }
        public string Nombre { get; set; }
        public short? Estado { get; set; }
    }

    /// <summary>
    /// Carlos 28/12/26: ningún cobro se apunta en una ficha anulada, liquide o no una deuda. Si el número está mal tecleado, el dinero se
    /// quedaría en una ficha que nadie mira; si de verdad es esa ficha y debe algo, primero se recupera, se cobra y se vuelve a anular.
    /// Pura, sin base de datos.
    /// </summary>
    public static class ReglaCobroClienteAnulado
    {
        /// <summary>
        /// Línea de cliente, de pago y al haber. Una devolución al cliente va al debe: no es un cobro.
        /// </summary>
        public static bool EsCobroDeCliente(PreContabilidad linea) =>
            linea != null
            && linea.TipoCuenta?.Trim() == Constantes.Contabilidad.TiposCuenta.CLIENTE
            && linea.TipoApunte?.Trim() == Constantes.TiposExtractoCliente.PAGO
            && linea.Haber > linea.Debe;

        public static List<PreContabilidad> Candidatas(IEnumerable<PreContabilidad> lineas) =>
            (lineas ?? Enumerable.Empty<PreContabilidad>())
                .Where(l => EsCobroDeCliente(l) && !string.IsNullOrWhiteSpace(l.Nº_Cuenta))
                .ToList();

        /// <summary>El motivo (de usted) por el que no se puede apuntar, o null si no hay ningún cobro en una ficha anulada.</summary>
        public static string Motivo(IEnumerable<PreContabilidad> lineas, IEnumerable<FichaClienteEstado> fichas)
        {
            List<FichaClienteEstado> leidas = (fichas ?? Enumerable.Empty<FichaClienteEstado>()).Where(f => f != null).ToList();
            foreach (PreContabilidad linea in Candidatas(lineas))
            {
                FichaClienteEstado ficha = FichaDeLaLinea(linea, leidas);
                if (ficha?.Estado < Constantes.Clientes.Estados.VISITA_PRESENCIAL)
                {
                    string nombre = string.IsNullOrWhiteSpace(ficha.Nombre) ? string.Empty : $" ({ficha.Nombre.Trim()})";
                    return $"El cliente {linea.Nº_Cuenta.Trim()}, contacto {ficha.Contacto?.Trim()}{nombre}, está anulado: no se le puede apuntar " +
                        "un cobro. Compruebe el número; si de verdad es esa ficha, recupérela antes de cobrar.";
                }
            }
            return null;
        }

        /// <summary>
        /// Manda la ficha de la empresa 1 (la de la espejo es una copia, prdCopiarCliente); si allí no existe, la de la empresa de la línea.
        /// Sin ficha, null: se queda como estaba.
        /// </summary>
        private static FichaClienteEstado FichaDeLaLinea(PreContabilidad linea, List<FichaClienteEstado> fichas)
        {
            List<FichaClienteEstado> suyas = fichas
                .Where(f => Igual(f.Cliente, linea.Nº_Cuenta) && Igual(f.Contacto, linea.Contacto))
                .ToList();
            return suyas.FirstOrDefault(f => Igual(f.Empresa, Constantes.Empresas.EMPRESA_POR_DEFECTO))
                ?? suyas.FirstOrDefault(f => Igual(f.Empresa, linea.Empresa));
        }

        private static bool Igual(string a, string b) =>
            string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
