using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace NestoAPI.Infraestructure.Remesas.ModeloImpagados
{
    /// <summary>
    /// NestoAPI#896, corte gestiones (02/12/26): EL GRUPO DE CONTROL. Una parte de los clientes que saldrían «Llamar» o «WhatsApp» se deja
    /// solo con el correo de siempre, al azar, para poder medir si llamar sirve (sin él, el modelo aprende de lo que él mismo ha
    /// cambiado). PURA: todas las constantes aquí. La unidad es el CLIENTE (todos sus recibos van juntos) y el sorteo es estable: el mismo
    /// cliente sale lo mismo todo el mes y se vuelve a sortear cada mes. Los recibos grandes nunca son control.
    /// </summary>
    public static class ReglaControlImpago
    {
        /// <summary>Sal del sorteo: cambiarla rehace el reparto de todos los clientes.</summary>
        public const string SAL = "impagos-control-v1";
        /// <summary>El porcentaje se lee de ParametrosUsuario «(defecto)» (<see cref="PorcentajeControlImpagos"/>): de 0 a este tope.</summary>
        public const int PORCENTAJE_MAXIMO = 50;
        private const int MODULO = 10000;

        public const string TEXTO_ACCION_CONTROL = "Solo el correo de siempre (grupo de control: no llamar ni escribir)";
        public const string MOTIVO_ACCION_CONTROL = "grupo de control: se deja sin gestionar para medir si llamar sirve";

        /// <summary>
        /// SHA-256 de «empresa|cliente|AAAAMM|sal»; los 4 primeros bytes como entero sin signo (big-endian, para que no dependa de la
        /// máquina), módulo 10000, por debajo de porcentaje × 100. Porcentaje 0 (o menos) = nunca.
        /// </summary>
        public static bool EsControl(string empresa, string cliente, DateTime hoy, double porcentaje)
        {
            if (porcentaje <= 0)
            {
                return false;
            }
            return Cubeta(empresa, cliente, hoy) < porcentaje * 100;
        }

        /// <summary>La cubeta del cliente ese mes (0-9999).</summary>
        internal static uint Cubeta(string empresa, string cliente, DateTime hoy)
        {
            string clave = $"{(empresa ?? string.Empty).Trim()}|{(cliente ?? string.Empty).Trim()}|{hoy:yyyyMM}|{SAL}";
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(clave));
            }
            uint valor = ((uint)hash[0] << 24) | ((uint)hash[1] << 16) | ((uint)hash[2] << 8) | hash[3];
            return valor % MODULO;
        }

        /// <summary>Las acciones que el control puede quitar: las que suponen gestionar el recibo.</summary>
        public static bool SeGestiona(AccionImpago? accion) => accion == AccionImpago.Llamar || accion == AccionImpago.WhatsApp;

        /// <summary>
        /// Si un cliente entra en el grupo de control: alguno de sus recibos sale «Llamar» o «WhatsApp», los recibos suyos que se miran
        /// suman menos de <see cref="ReglaAccionImpago.IMPORTE_GRANDE"/> y le toca en el sorteo del mes.
        /// </summary>
        public static bool ClienteEnControl(string empresa, string cliente, DateTime hoy, double porcentaje, IEnumerable<AccionImpago?> acciones,
            decimal importeCliente)
        {
            if (porcentaje <= 0 || acciones == null || !acciones.Any(SeGestiona))
            {
                return false;
            }
            return importeCliente < ReglaAccionImpago.IMPORTE_GRANDE && EsControl(empresa, cliente, hoy, porcentaje);
        }
    }
}
