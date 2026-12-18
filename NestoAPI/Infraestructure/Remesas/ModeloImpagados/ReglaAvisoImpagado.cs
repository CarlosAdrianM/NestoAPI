using NestoAPI.Models.Remesas;
using System;
using System.Collections.Generic;
using System.Linq;

namespace NestoAPI.Infraestructure.Remesas.ModeloImpagados
{
    /// <summary>
    /// Nesto#666 (Carlos, 18/12/26): en la pestaña Impagados de Remesas, cómo se avisó al cliente ANTES de girar el recibo que ha vuelto.
    /// Sale de las gestiones apuntadas en dbo.RemesasGestionesImpago (NestoAPI#896, corte gestiones). Regla de Carlos: «el correo
    /// estándar se manda a todos, así que si no hay nada registrado, damos por hecho que se mandó el correo». PURA: todos los textos aquí.
    /// <para>Cuál manda si hay varias: la MÁS FUERTE (Llamada &gt; WhatsApp &gt; Correo) y, dentro del mismo canal, la más reciente. Su
    /// usuario, fecha y resultado son los del aviso. La nota, la de esa gestión; si no tiene, la última nota escrita en otra. Todas van
    /// en <see cref="AvisoImpagadoDTO.Gestiones"/>, por orden de fecha.</para>
    /// </summary>
    public static class ReglaAvisoImpagado
    {
        public const string TIPO_CORREO_ESTANDAR = "CorreoEstandar";
        public const string TIPO_CORREO = ReglaGestionImpago.CANAL_CORREO;
        public const string TIPO_WHATSAPP = ReglaGestionImpago.CANAL_WHATSAPP;
        public const string TIPO_LLAMADA = ReglaGestionImpago.CANAL_LLAMADA;

        public const string TEXTO_CORREO_ESTANDAR = "Correo estándar";
        public const string TEXTO_CORREO = "Correo";
        public const string TEXTO_WHATSAPP = "WhatsApp";
        public const string TEXTO_LLAMADA = "Llamada";

        /// <summary>
        /// Una gestión cuenta para un impagado si es del mismo cliente, documento y efecto y se apuntó como mucho tantos días antes de la
        /// devolución (o ese mismo día). La gestión se hace antes de girar y la devolución llega en los 45 días siguientes al giro
        /// (<see cref="ConstructorRasgosImpagos.DIAS_ETIQUETA"/>); 60 deja margen para los candidatos mirados unos días antes de la remesa.
        /// </summary>
        public const int DIAS_VENTANA = 60;

        /// <summary>El apunte de los gastos de la devolución no es un recibo: no lleva aviso.</summary>
        public const string PREFIJO_GASTOS = "Gastos Impagado";

        /// <summary>Llamada 3, WhatsApp 2, Correo apuntado 1; el correo estándar (o un canal que no se conoce) 0.</summary>
        public static int Fuerza(string tipo)
        {
            switch (ReglaGestionImpago.NormalizarCanal(tipo))
            {
                case ReglaGestionImpago.CANAL_LLAMADA:
                    return 3;
                case ReglaGestionImpago.CANAL_WHATSAPP:
                    return 2;
                case ReglaGestionImpago.CANAL_CORREO:
                    return 1;
                default:
                    return 0;
            }
        }

        public static string Texto(string tipo)
        {
            switch (ReglaGestionImpago.NormalizarCanal(tipo))
            {
                case ReglaGestionImpago.CANAL_LLAMADA:
                    return TEXTO_LLAMADA;
                case ReglaGestionImpago.CANAL_WHATSAPP:
                    return TEXTO_WHATSAPP;
                case ReglaGestionImpago.CANAL_CORREO:
                    return TEXTO_CORREO;
                default:
                    return TEXTO_CORREO_ESTANDAR;
            }
        }

        public static bool EsApunteDeGastos(string concepto)
            => concepto != null && concepto.TrimStart().StartsWith(PREFIJO_GASTOS, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// El aviso de un recibo devuelto con sus gestiones (null o vacía = correo estándar). Las de un canal que no se conoce no cuentan.
        /// </summary>
        public static AvisoImpagadoDTO Decidir(IEnumerable<GestionImpagoDTO> gestiones)
        {
            List<GestionImpagoDTO> validas = (gestiones ?? Enumerable.Empty<GestionImpagoDTO>())
                .Where(g => g != null && Fuerza(g.Canal) > 0)
                .OrderBy(g => g.Fecha).ThenBy(g => g.Id)
                .ToList();
            if (validas.Count == 0)
            {
                return new AvisoImpagadoDTO { Tipo = TIPO_CORREO_ESTANDAR, Texto = TEXTO_CORREO_ESTANDAR };
            }

            GestionImpagoDTO principal = validas
                .OrderByDescending(g => Fuerza(g.Canal)).ThenByDescending(g => g.Fecha).ThenByDescending(g => g.Id)
                .First();
            string nota = Limpia(principal.Nota)
                ?? validas.AsEnumerable().Reverse().Select(g => Limpia(g.Nota)).FirstOrDefault(n => n != null);

            return new AvisoImpagadoDTO
            {
                Tipo = ReglaGestionImpago.NormalizarCanal(principal.Canal),
                Texto = Texto(principal.Canal),
                Usuario = principal.Usuario,
                Fecha = principal.Fecha,
                Resultado = principal.Resultado,
                TextoResultado = principal.TextoResultado ?? ReglaGestionImpago.TextoResultado(principal.Resultado),
                Nota = nota,
                Gestiones = validas.Select(g => new GestionAvisoImpagadoDTO
                {
                    Tipo = ReglaGestionImpago.NormalizarCanal(g.Canal),
                    Texto = Texto(g.Canal),
                    Usuario = g.Usuario,
                    Fecha = g.Fecha,
                    Resultado = g.Resultado,
                    TextoResultado = g.TextoResultado ?? ReglaGestionImpago.TextoResultado(g.Resultado),
                    Nota = Limpia(g.Nota)
                }).ToList()
            };
        }

        /// <summary>
        /// Pone el aviso a cada movimiento del asiento de impagados. <paramref name="gestionesPorImpagado"/> = las gestiones de cada
        /// Nº de orden del IMPAGADO (vacío o sin entrada = correo estándar); null = no se han podido leer: el aviso va a null (la pantalla
        /// lo deja en blanco, no dice «Correo estándar» sin saberlo). Los apuntes de gastos, siempre null.
        /// </summary>
        public static void Aplicar(IEnumerable<MovimientoRemesaDTO> movimientos, IReadOnlyDictionary<int, List<GestionImpagoDTO>> gestionesPorImpagado)
        {
            if (movimientos == null)
            {
                return;
            }
            foreach (MovimientoRemesaDTO movimiento in movimientos.Where(m => m != null))
            {
                if (gestionesPorImpagado == null || EsApunteDeGastos(movimiento.Concepto))
                {
                    movimiento.Aviso = null;
                    continue;
                }
                movimiento.Aviso = Decidir(gestionesPorImpagado.TryGetValue(movimiento.Id, out List<GestionImpagoDTO> suyas) ? suyas : null);
            }
        }

        private static string Limpia(string nota) => string.IsNullOrWhiteSpace(nota) ? null : nota.Trim();
    }
}
